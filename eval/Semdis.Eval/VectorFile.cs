using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Semdis.Eval;

/// <summary>Keeps the vectors of a list of questions on disk, because embedding 100,000 questions takes far longer than comparing the indexes.</summary>
public static class VectorFile
{
    /// <summary>Returns the vectors from the file for exactly these questions, or embeds them and writes that file.</summary>
    /// <param name="folder">The folder of the model at its pinned revision, so vectors of different models never mix.</param>
    /// <param name="questions">The questions.</param>
    /// <param name="dimensions">The length of one vector.</param>
    /// <param name="embed">Embeds one question.</param>
    /// <returns>One vector for each question, in order.</returns>
    public static float[][] LoadOrCreate(string folder, IReadOnlyList<string> questions, int dimensions, Func<string, float[]> embed)
    {
        ArgumentNullException.ThrowIfNull(questions);
        ArgumentNullException.ThrowIfNull(embed);
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', questions))));
        string path = Path.Combine(folder, $"vectors-{questions.Count}-{hash[..16]}.f32");
        if (File.Exists(path) && new FileInfo(path).Length == (long)questions.Count * dimensions * sizeof(float))
        {
            Console.WriteLine($"Vectors read from {path}");
            return Read(path, questions.Count, dimensions);
        }

        Console.WriteLine($"Embedding {questions.Count} questions into {path}");
        float[][] vectors = [.. questions.Select(embed)];
        string partial = path + ".partial";
        using (FileStream file = File.Create(partial))
        {
            foreach (float[] vector in vectors)
            {
                file.Write(MemoryMarshal.AsBytes<float>(vector));
            }
        }

        File.Move(partial, path, overwrite: true);
        return vectors;
    }

    private static float[][] Read(string path, int count, int dimensions)
    {
        using FileStream file = File.OpenRead(path);
        float[][] vectors = new float[count][];
        for (int i = 0; i < count; i++)
        {
            vectors[i] = new float[dimensions];
            file.ReadExactly(MemoryMarshal.AsBytes(vectors[i].AsSpan()));
        }

        return vectors;
    }
}
