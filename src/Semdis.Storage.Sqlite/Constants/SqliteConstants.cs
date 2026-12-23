using System.Text;

namespace Semdis.Storage.Sqlite.Constants;

/// <summary>Constants of the Semdis.Storage.Sqlite package: defaults, names, SQL and messages.</summary>
internal static class SqliteConstants
{
    /// <summary>The diagnostic id of the experimental types, the same as in Semdis.Abstractions.</summary>
    internal const string ExperimentalId = "SEMDIS001";

    /// <summary>Default values.</summary>
    internal static class Defaults
    {
        /// <summary>
        /// The seconds a command waits for a lock when the connection string sets no <c>Default Timeout</c>. The driver's own 30 seconds
        /// are too long for a cache: the wait blocks the calling thread and does not observe cancellation.
        /// </summary>
        internal const int BusyTimeoutSeconds = 5;
    }

    /// <summary>Names of tables and connection string keywords.</summary>
    internal static class Names
    {
        /// <summary>The prefix of every table name.</summary>
        internal const string TablePrefix = "semdis_";

        /// <summary>The end of the name of a cache's records table. A <c>$</c> in the encoded cache name is always followed by four hex digits.</summary>
        internal const string RecordsSuffix = "$records";

        /// <summary>The end of the name of a cache's scope states table.</summary>
        internal const string StatesSuffix = "$states";

        /// <summary>Surrounds a table name in SQL.</summary>
        internal const char IdentifierQuote = '"';

        /// <summary>Starts an encoded character of a cache name in a table name.</summary>
        internal const char Escape = '$';

        /// <summary>The format of the code of an encoded character.</summary>
        internal const string EscapeFormat = "x4";

        /// <summary>The schema of the database file, before a table name.</summary>
        internal const string Schema = "main.";

        /// <summary>The connection string keyword of the command timeout.</summary>
        internal const string DefaultTimeoutKeyword = "Default Timeout";

        /// <summary>The journal mode the store needs, as SQLite reports it.</summary>
        internal const string WriteAheadLog = "wal";
    }

    /// <summary>Limits of SQLite and of the store.</summary>
    internal static class Limits
    {
        /// <summary>The longest string, blob or row of the bundled SQLite, in bytes (<c>SQLITE_MAX_LENGTH</c>).</summary>
        internal const long MaxValueBytes = 1_000_000_000;

        /// <summary>The records a listing without content reads at once.</summary>
        internal const int ListPage = 256;

        /// <summary>The value of <c>LIMIT</c> that means none.</summary>
        internal const int NoLimit = -1;
    }

    /// <summary>SQLite result codes.</summary>
    internal static class ErrorCodes
    {
        /// <summary><c>SQLITE_TOOBIG</c>: a value or row is over the length limit.</summary>
        internal const int TooBig = 18;
    }

    /// <summary>
    /// The SQL. Format argument {0} is the quoted records table or, in the statements about states, the quoted states table. Every
    /// value is a named parameter. Table names are quoted, and hold no quote character.
    /// </summary>
    internal static class Sql
    {
        /// <summary>Turns on write-ahead logging, which the database file keeps. Returns the journal mode in effect.</summary>
        internal const string UseWriteAheadLog = "PRAGMA journal_mode=WAL";

        /// <summary>
        /// Makes every commit of this connection reach the disk before it returns. On macOS a plain sync leaves the data in the drive's
        /// cache, so <c>fullfsync</c> is needed too; it has no effect on other systems.
        /// </summary>
        internal const string DurableCommits = "PRAGMA synchronous=FULL; PRAGMA fullfsync=ON";

        /// <summary>
        /// Creates a cache's records table: one record for each scope and key. The content columns are last, so a listing without content
        /// does not read through a large answer to reach the columns after it.
        /// </summary>
        internal const string CreateRecords =
            "CREATE TABLE IF NOT EXISTS {0} (scope TEXT NOT NULL, key TEXT NOT NULL, id TEXT NOT NULL, version INTEGER NOT NULL, tags TEXT NOT NULL, "
            + "expires INTEGER NOT NULL, question TEXT NOT NULL, response TEXT NOT NULL, embedding BLOB NOT NULL, PRIMARY KEY (scope, key))";

        /// <summary>Creates a cache's scope states table. Its rows are never deleted.</summary>
        internal const string CreateStates = "CREATE TABLE IF NOT EXISTS {0} (scope TEXT NOT NULL PRIMARY KEY, version INTEGER NOT NULL, data TEXT NOT NULL)";

        /// <summary>Reads a state.</summary>
        internal const string ReadState = "SELECT version, data FROM {0} WHERE scope = $scope";

        /// <summary>Writes the first state of a scope, unless it has one.</summary>
        internal const string InsertState = "INSERT OR IGNORE INTO {0} (scope, version, data) VALUES ($scope, $version, $data)";

        /// <summary>Writes a later state, only over the one before it.</summary>
        internal const string UpdateState = "UPDATE {0} SET version = $version, data = $data WHERE scope = $scope AND version = $version - 1";

        /// <summary>The columns every record read returns.</summary>
        private const string Columns = "SELECT scope, key, id, version, tags, expires";

        /// <summary>The content columns, after the others.</summary>
        private const string ContentColumns = ", question, response, embedding";

        /// <summary>Reads one record.</summary>
        internal const string ReadRecord = Columns + ContentColumns + " FROM {0} WHERE scope = $scope AND key = $key";

        /// <summary>Lists the records of the cache with their content.</summary>
        internal const string ListAll = Columns + ContentColumns + " FROM {0}";

        /// <summary>Lists the records of the cache without their content.</summary>
        internal const string ListAllWithoutContent = Columns + " FROM {0}";

        /// <summary>Added to a listing to start it after a record, in the order of the primary key.</summary>
        internal const string AfterRecord = " WHERE (scope, key) > ($scope, $afterKey)";

        /// <summary>
        /// The same within one scope. It is not <see cref="AfterRecord"/> with a condition on the scope: SQLite then goes through every
        /// earlier record of the scope again for each page.
        /// </summary>
        internal const string AfterRecordInScope = " WHERE scope = $scope AND key > $afterKey";

        /// <summary>Ends a listing.</summary>
        internal const string Page = " ORDER BY scope, key LIMIT $limit";

        /// <summary>Whether a record is there.</summary>
        internal const string RecordExists = "SELECT EXISTS (SELECT 1 FROM {0} WHERE scope = $scope AND key = $key)";

        /// <summary>Upserts a record. It changes no row when the stored one has a greater version.</summary>
        internal const string Upsert =
            "INSERT INTO {0} (scope, key, id, version, question, response, tags, embedding, expires) "
            + "VALUES ($scope, $key, $id, $version, $question, $response, $tags, $embedding, $expires) "
            + "ON CONFLICT (scope, key) DO UPDATE SET id = excluded.id, version = excluded.version, question = excluded.question, "
            + "response = excluded.response, tags = excluded.tags, embedding = excluded.embedding, expires = excluded.expires "
            + "WHERE excluded.version >= version";

        /// <summary>Deletes a record only while it has the given id.</summary>
        internal const string Delete = "DELETE FROM {0} WHERE scope = $scope AND key = $key AND id = $id";

        /// <summary>Counts the records of the cache.</summary>
        internal const string Count = "SELECT count(*) FROM {0}";
    }

    /// <summary>Parameter names.</summary>
    internal static class Parameters
    {
        /// <summary>The <c>$scope</c> parameter.</summary>
        internal const string Scope = "$scope";

        /// <summary>The <c>$afterKey</c> parameter: the key of the last record of the page before.</summary>
        internal const string AfterKey = "$afterKey";

        /// <summary>The <c>$limit</c> parameter.</summary>
        internal const string Limit = "$limit";

        /// <summary>The <c>$key</c> parameter.</summary>
        internal const string Key = "$key";

        /// <summary>The <c>$id</c> parameter.</summary>
        internal const string Id = "$id";

        /// <summary>The <c>$version</c> parameter.</summary>
        internal const string Version = "$version";

        /// <summary>The <c>$data</c> parameter.</summary>
        internal const string Data = "$data";

        /// <summary>The <c>$question</c> parameter.</summary>
        internal const string Question = "$question";

        /// <summary>The <c>$response</c> parameter.</summary>
        internal const string Response = "$response";

        /// <summary>The <c>$tags</c> parameter.</summary>
        internal const string Tags = "$tags";

        /// <summary>The <c>$embedding</c> parameter.</summary>
        internal const string Embedding = "$embedding";

        /// <summary>The <c>$expires</c> parameter.</summary>
        internal const string Expires = "$expires";
    }

    /// <summary>Exception messages.</summary>
    internal static class Messages
    {
        /// <summary>Composite format for a database that cannot use write-ahead logging: the journal mode it reported.</summary>
        internal const string NotDurableFormat =
            "The SQLite store needs a database file that can use write-ahead logging, but the journal mode is '{0}'. An in-memory or temporary database loses its entries; set Data Source to a file on a local disk.";

        /// <summary>The parsed form of <see cref="NotDurableFormat"/>.</summary>
        internal static readonly CompositeFormat NotDurable = CompositeFormat.Parse(NotDurableFormat);
    }
}
