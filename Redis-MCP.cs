using FreeRedis;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text;

namespace Redis_MCP
{
    [McpServerToolType]
    public static class Redis_MCP
    {
        private static readonly Dictionary<string, RedisClient> _connections = new();
        private static readonly object _lock = new();

        private static string NormalizeConnectionString(string connectionString)
        {
            if (connectionString.StartsWith("redis://", StringComparison.OrdinalIgnoreCase) ||
                connectionString.StartsWith("rediss://", StringComparison.OrdinalIgnoreCase))
            {
                var isSsl = connectionString.StartsWith("rediss://", StringComparison.OrdinalIgnoreCase);
                var uri = new Uri(connectionString);
                var host = uri.Host;
                var port = uri.Port > 0 ? uri.Port : 6379;
                var connStr = $"{host}:{port}";

                if (!string.IsNullOrEmpty(uri.UserInfo))
                {
                    var userInfo = Uri.UnescapeDataString(uri.UserInfo);
                    var colonIndex = userInfo.IndexOf(':');
                    if (colonIndex >= 0 && colonIndex < userInfo.Length - 1)
                        connStr += $",password={userInfo[(colonIndex + 1)..]}";
                    else if (colonIndex < 0)
                        connStr += $",password={userInfo}";
                }

                if (!string.IsNullOrEmpty(uri.AbsolutePath) && uri.AbsolutePath != "/")
                {
                    var dbStr = uri.AbsolutePath.TrimStart('/');
                    if (int.TryParse(dbStr, out var db))
                        connStr += $",defaultDatabase={db}";
                }

                if (isSsl)
                    connStr += ",ssl=true";

                return connStr;
            }

            return connectionString;
        }

        private static RedisClient GetClient(string connectionString)
        {
            lock (_lock)
            {
                if (_connections.TryGetValue(connectionString, out var existing))
                    return existing;

                var normalized = NormalizeConnectionString(connectionString);
                var client = new RedisClient(normalized);
                _connections[connectionString] = client;
                return client;
            }
        }

        // ── Server Info ──

        [McpServerTool, Description("Get Redis server info including version, memory, and clients.")]
        public static string GetRedisInfo(
            [Description("Redis connection string")] string connectionString)
        {
            try
            {
                var cli = GetClient(connectionString);
                return cli.Info();
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("List all available Redis database numbers that have keys.")]
        public static string ListDatabases(
            [Description("Redis connection string")] string connectionString)
        {
            try
            {
                var cli = GetClient(connectionString);
                var info = cli.Info("keyspace");
                return string.IsNullOrWhiteSpace(info) ? "No databases with keys found." : info;
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Get the number of keys in a specific Redis database.")]
        public static string GetDbSize(
            [Description("Redis connection string")] string connectionString,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var size = db.DbSize();
                return $"Database {database} has {size} keys.";
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        // ── Key Operations ──

        [McpServerTool, Description("Search for keys matching a pattern using SCAN. Use * for wildcard.")]
        public static string SearchKeys(
            [Description("Redis connection string")] string connectionString,
            [Description("Key pattern to search (e.g. 'user:*', '*session*', '*')")] string pattern,
            [Description("Database number (default 0)")] int database = 0,
            [Description("Max number of keys to return (default 100)")] int maxCount = 100)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var keys = db.Keys(pattern).Take(maxCount).ToList();
                if (keys.Count == 0)
                    return $"No keys found matching '{pattern}' in database {database}.";

                var result = new StringBuilder();
                result.AppendLine($"Found {keys.Count} key(s) matching '{pattern}' in database {database}:");
                foreach (var key in keys)
                    result.AppendLine($"  {key}");
                return result.ToString();
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Get the type of a Redis key (string, list, set, zset, hash, stream).")]
        public static string GetKeyType(
            [Description("Redis connection string")] string connectionString,
            [Description("The key name")] string key,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var type = db.Type(key);
                var ttl = db.Ttl(key);
                var ttlStr = ttl >= 0 ? $", TTL: {ttl}s" : ", TTL: none (persistent)";
                return $"Key '{key}' -> Type: {type}{ttlStr}";
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Get the value of a key. Automatically handles strings, lists, sets, sorted sets, and hashes.")]
        public static string GetValue(
            [Description("Redis connection string")] string connectionString,
            [Description("The key name")] string key,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var type = db.Type(key);
                var result = new StringBuilder();
                result.AppendLine($"Key: {key} (Type: {type}, DB: {database})");

                switch (type)
                {
                    case KeyType.@string:
                        result.AppendLine($"Value: {db.Get(key)}");
                        break;
                    case KeyType.list:
                        var list = db.LRange(key, 0, -1);
                        result.AppendLine($"Items ({list.Length}):");
                        for (int i = 0; i < list.Length; i++)
                            result.AppendLine($"  [{i}] {list[i]}");
                        break;
                    case KeyType.set:
                        var members = db.SMembers(key);
                        result.AppendLine($"Members ({members.Length}):");
                        foreach (var m in members)
                            result.AppendLine($"  {m}");
                        break;
                    case KeyType.zset:
                        var zMembers = db.ZRangeWithScores(key, 0, -1);
                        result.AppendLine($"Members ({zMembers.Length}):");
                        foreach (var m in zMembers)
                            result.AppendLine($"  {m.member} (score: {m.score})");
                        break;
                    case KeyType.hash:
                        var entries = db.HGetAll(key);
                        result.AppendLine($"Fields ({entries.Count}):");
                        foreach (var kvp in entries)
                            result.AppendLine($"  {kvp.Key}: {kvp.Value}");
                        break;
                    case KeyType.stream:
                        var streamEntries = db.XRange(key, "-", "+", 50);
                        result.AppendLine($"Stream entries (showing up to 50):");
                        foreach (var se in streamEntries)
                        {
                            result.Append($"  {se.id}: ");
                            result.AppendLine(string.Join(", ", se.fieldValues.Select((v, i) => i % 2 == 0 ? $"{v}=" : v).Chunk(2).Select(c => string.Join("", c))));
                        }
                        break;
                    case KeyType.none:
                        result.AppendLine("Key does not exist.");
                        break;
                    default:
                        result.AppendLine($"Unsupported type: {type}");
                        break;
                }
                return result.ToString();
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Get values for multiple keys at once using MGET. Returns key-value pairs.")]
        public static string MGet(
            [Description("Redis connection string")] string connectionString,
            [Description("Comma-separated list of key names")] string keys,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var keyList = keys.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (keyList.Length == 0)
                    return "Error: No keys provided.";

                var values = db.MGet(keyList);
                var result = new StringBuilder();
                result.AppendLine($"Retrieved {keyList.Length} key(s) from database {database}:");
                for (int i = 0; i < keyList.Length; i++)
                {
                    var val = values[i] ?? "(nil)";
                    result.AppendLine($"  {keyList[i]}: {val}");
                }
                return result.ToString();
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Search keys matching a pattern and return their values. Supports pagination with page and pageSize parameters.")]
        public static string SearchKeysWithValues(
            [Description("Redis connection string")] string connectionString,
            [Description("Key pattern to search (e.g. 'user:*', '*session*', '*')")] string pattern,
            [Description("Database number (default 0)")] int database = 0,
            [Description("Page number, starting from 1 (default 1)")] int page = 1,
            [Description("Number of items per page (default 20, max 100)")] int pageSize = 20)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);

                if (page < 1) page = 1;
                if (pageSize < 1) pageSize = 20;
                if (pageSize > 100) pageSize = 100;

                var skip = (page - 1) * pageSize;
                var keys = db.Keys(pattern).Skip(skip).Take(pageSize).ToList();

                if (keys.Count == 0)
                    return $"No keys found matching '{pattern}' on page {page} (database {database}).";

                var stringKeys = keys.Select(k => (string)k).ToArray();
                var values = db.MGet(stringKeys);

                var result = new StringBuilder();
                result.AppendLine($"Page {page} (pageSize: {pageSize}) matching '{pattern}' in database {database}:");
                result.AppendLine($"Showing {keys.Count} key(s):");
                result.AppendLine();
                for (int i = 0; i < keys.Count; i++)
                {
                    var val = values[i] ?? "(nil)";
                    result.AppendLine($"[{skip + i + 1}] {stringKeys[i]}:");
                    result.AppendLine($"    {val}");
                }
                return result.ToString();
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        // ── Hash Operations ──

        [McpServerTool, Description("Get a specific field from a hash.")]
        public static string HashGet(
            [Description("Redis connection string")] string connectionString,
            [Description("The hash key")] string key,
            [Description("The field name")] string field,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var val = db.HGet(key, field);
                return val == null ? $"Field '{field}' not found in hash '{key}'." : $"{field}: {val}";
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Get a range of items from a list. Use start/stop for pagination (0-based, inclusive). Use -1 for last element.")]
        public static string ListRange(
            [Description("Redis connection string")] string connectionString,
            [Description("The list key")] string key,
            [Description("Start index (default 0)")] long start = 0,
            [Description("Stop index, inclusive (default -1 for end)")] long stop = -1,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var totalLength = db.LLen(key);
                var items = db.LRange(key, start, stop);
                var result = new StringBuilder();
                result.AppendLine($"List '{key}' — showing [{start}..{stop}] of {totalLength} total items:");
                for (long i = 0; i < items.Length; i++)
                    result.AppendLine($"  [{start + i}] {items[i]}");
                return result.ToString();
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Get the length of a list.")]
        public static string ListLength(
            [Description("Redis connection string")] string connectionString,
            [Description("The list key")] string key,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                return $"List '{key}' has {db.LLen(key)} items.";
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        // ── Hash Pagination ──

        [McpServerTool, Description("Get multiple specific fields from a hash (partial read).")]
        public static string HashGetMultiple(
            [Description("Redis connection string")] string connectionString,
            [Description("The hash key")] string key,
            [Description("Comma-separated field names to retrieve")] string fields,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var fieldList = fields.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                var values = db.HMGet(key, fieldList);
                var result = new StringBuilder();
                result.AppendLine($"Hash '{key}' — {fieldList.Length} field(s):");
                for (int i = 0; i < fieldList.Length; i++)
                    result.AppendLine($"  {fieldList[i]}: {values[i] ?? "(nil)"}");
                return result.ToString();
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Scan hash fields with a pattern and optional count limit.")]
        public static string HashScan(
            [Description("Redis connection string")] string connectionString,
            [Description("The hash key")] string key,
            [Description("Pattern to match field names (e.g. 'user_*', '*name*', '*')")] string pattern = "*",
            [Description("Max number of fields to return (default 50)")] int maxCount = 50,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var entries = db.HScan(key, 0, pattern, maxCount);
                var totalFields = db.HLen(key);
                var result = new StringBuilder();
                result.AppendLine($"Hash '{key}' — showing results of {totalFields} total fields (pattern: '{pattern}'):");
                for (int i = 0; i < entries.items.Length; i += 2)
                    result.AppendLine($"  {entries.items[i]}: {(i + 1 < entries.items.Length ? entries.items[i + 1] : "")}");
                return result.ToString();
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Check if a field exists in a hash.")]
        public static string HashExists(
            [Description("Redis connection string")] string connectionString,
            [Description("The hash key")] string key,
            [Description("The field name")] string field,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var exists = db.HExists(key, field);
                return exists ? $"Field '{field}' exists in hash '{key}'." : $"Field '{field}' does NOT exist in hash '{key}'.";
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Get the number of fields in a hash.")]
        public static string HashLength(
            [Description("Redis connection string")] string connectionString,
            [Description("The hash key")] string key,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                return $"Hash '{key}' has {db.HLen(key)} fields.";
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        // ── Sorted Set Operations ──

        [McpServerTool, Description("Get items from a sorted set by rank range (pagination). 0-based, inclusive.")]
        public static string SortedSetRangeByRank(
            [Description("Redis connection string")] string connectionString,
            [Description("The sorted set key")] string key,
            [Description("Start rank (default 0)")] long start = 0,
            [Description("Stop rank, inclusive (default -1 for end)")] long stop = -1,
            [Description("Set to true for descending order")] bool descending = false,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var members = descending
                    ? db.ZRevRangeWithScores(key, start, stop)
                    : db.ZRangeWithScores(key, start, stop);
                var total = db.ZCard(key);
                var result = new StringBuilder();
                result.AppendLine($"Sorted set '{key}' — [{start}..{stop}] of {total} total ({(descending ? "desc" : "asc")}):");
                foreach (var m in members)
                    result.AppendLine($"  {m.member} (score: {m.score})");
                return result.ToString();
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Get items from a sorted set by score range.")]
        public static string SortedSetRangeByScore(
            [Description("Redis connection string")] string connectionString,
            [Description("The sorted set key")] string key,
            [Description("Min score (use '-inf' for negative infinity)")] string minScore = "-inf",
            [Description("Max score (use '+inf' for positive infinity)")] string maxScore = "+inf",
            [Description("Max number of items to return (default 50)")] int count = 50,
            [Description("Number of items to skip (default 0)")] long skip = 0,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var min = minScore == "-inf" ? decimal.MinValue : decimal.Parse(minScore);
                var max = maxScore == "+inf" ? decimal.MaxValue : decimal.Parse(maxScore);
                var members = db.ZRangeByScoreWithScores(key, min, max, count, (int)skip);
                var result = new StringBuilder();
                result.AppendLine($"Sorted set '{key}' — score [{minScore}..{maxScore}], skip={skip}, count={count}:");
                foreach (var m in members)
                    result.AppendLine($"  {m.member} (score: {m.score})");
                return result.ToString();
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Get the length of a sorted set.")]
        public static string SortedSetLength(
            [Description("Redis connection string")] string connectionString,
            [Description("The sorted set key")] string key,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                return $"Sorted set '{key}' has {db.ZCard(key)} members.";
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        // ── Set Operations ──

        [McpServerTool, Description("Check if a value is a member of a set.")]
        public static string SetIsMember(
            [Description("Redis connection string")] string connectionString,
            [Description("The set key")] string key,
            [Description("The value to check")] string value,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var isMember = db.SIsMember(key, value);
                return isMember ? $"'{value}' IS a member of set '{key}'." : $"'{value}' is NOT a member of set '{key}'.";
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Get the number of members in a set.")]
        public static string SetLength(
            [Description("Redis connection string")] string connectionString,
            [Description("The set key")] string key,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                return $"Set '{key}' has {db.SCard(key)} members.";
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Get all members of a set.")]
        public static string SetMembers(
            [Description("Redis connection string")] string connectionString,
            [Description("The set key")] string key,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var members = db.SMembers(key);
                var result = new StringBuilder();
                result.AppendLine($"Set '{key}' — {members.Length} members:");
                foreach (var m in members)
                    result.AppendLine($"  {m}");
                return result.ToString();
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        // ── Stream Operations ──

        [McpServerTool, Description("Read entries from a Redis stream with optional count limit and ID range.")]
        public static string StreamRead(
            [Description("Redis connection string")] string connectionString,
            [Description("The stream key")] string key,
            [Description("Start ID (use '-' for beginning)")] string startId = "-",
            [Description("End ID (use '+' for end)")] string endId = "+",
            [Description("Max entries to return (default 50)")] int count = 50,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var entries = db.XRange(key, startId, endId, count);
                var length = db.XLen(key);
                var result = new StringBuilder();
                result.AppendLine($"Stream '{key}' — showing {entries.Length} of {length} total entries:");
                foreach (var e in entries)
                {
                    result.Append($"  {e.id}: ");
                    var fv = e.fieldValues;
                    var pairs = new List<string>();
                    for (int i = 0; i < fv.Length; i += 2)
                        pairs.Add($"{fv[i]}={( i + 1 < fv.Length ? fv[i + 1] : "")}");
                    result.AppendLine(string.Join(", ", pairs));
                }
                return result.ToString();
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        [McpServerTool, Description("Get the length of a stream.")]
        public static string StreamLength(
            [Description("Redis connection string")] string connectionString,
            [Description("The stream key")] string key,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                return $"Stream '{key}' has {db.XLen(key)} entries.";
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

        // ── Key Exists ──

        [McpServerTool, Description("Check if a key exists.")]
        public static string KeyExists(
            [Description("Redis connection string")] string connectionString,
            [Description("The key name")] string key,
            [Description("Database number (default 0)")] int database = 0)
        {
            try
            {
                var cli = GetClient(connectionString);
                using var db = cli.GetDatabase(database);
                var exists = db.Exists(key);
                return exists ? $"Key '{key}' EXISTS." : $"Key '{key}' does NOT exist.";
            }
            catch (Exception ex) { return $"Error: {ex.Message}"; }
        }

    }
}
