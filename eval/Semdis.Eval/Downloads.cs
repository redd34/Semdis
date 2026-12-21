using System.Security.Cryptography;

namespace Semdis.Eval;

/// <summary>Downloads a file once into the cache folder and checks it against a pinned SHA-256.</summary>
public static class Downloads
{
    /// <summary>Returns the cached file if its checksum matches; otherwise downloads it, checks it and keeps it.</summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="url">Where the file comes from.</param>
    /// <param name="sha256">The expected SHA-256, lower-case hex.</param>
    /// <param name="path">Where to keep the file.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The path of the verified file.</returns>
    /// <exception cref="InvalidDataException">The downloaded file does not match the checksum.</exception>
    public static async Task<string> GetVerifiedAsync(HttpClient http, Uri url, string sha256, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (File.Exists(path) && string.Equals(await HashAsync(path, cancellationToken).ConfigureAwait(false), sha256, StringComparison.Ordinal))
        {
            return path;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string partial = path + ".partial";
        await Console.Out.WriteLineAsync($"Downloading {url}").ConfigureAwait(false);
        using (HttpResponseMessage response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            FileStream file = File.Create(partial);
            await using (file.ConfigureAwait(false))
            {
                await response.Content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
            }
        }

        string actual = await HashAsync(partial, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actual, sha256, StringComparison.Ordinal))
        {
            File.Delete(partial);
            throw new InvalidDataException($"{url} has SHA-256 {actual}, expected {sha256}. The file changed upstream or the download was damaged; nothing was kept.");
        }

        File.Move(partial, path, overwrite: true);
        return path;
    }

    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        FileStream stream = File.OpenRead(path);
        await using (stream.ConfigureAwait(false))
        {
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        }
    }
}
