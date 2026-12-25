using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using WwanSmsToolkit.Interop;
using WwanSmsToolkit.Models;

namespace WwanSmsToolkit.Services;

public class DatabaseBackupBundle
{
    public string Format { get; set; } = "WwanSmsToolkit.Backup.v1";
    public DateTime ExportedAt { get; set; } = DateTime.Now;
    public List<SmsMessageItem> Messages { get; set; } = new();
    public List<ContactItem> Contacts { get; set; } = new();
}

public class DatabaseImportResult
{
    public string SourceFormat { get; set; } = string.Empty;
    public int ImportedMessages { get; set; }
    public int ImportedTemplates { get; set; }
    public int ImportedContacts { get; set; }
    public int SkippedDuplicates { get; set; }

    public string Summary =>
        $"格式: {SourceFormat}\n" +
        $"导入短信: {ImportedMessages} 条\n" +
        $"导入模板: {ImportedTemplates} 条\n" +
        $"导入联系人: {ImportedContacts} 位\n" +
        $"跳过重复: {SkippedDuplicates} 条";
}

/// <summary>
/// 数据库导入、导出与备份服务：
/// 1. 完美兼容原版 Mobile Broadband SMS Toolkit (MbnSms_zhcn.db，含自定义头部 "www.black-it.eu\0") 双向导入导出；
/// 2. 支持本软件标准数据库备份包 (.wwandb.json) 的一键备份、导出与恢复/合并。
/// </summary>
public class DatabaseMigrationService
{
    private static readonly byte[] LegacySqliteHeader = Encoding.ASCII.GetBytes("www.black-it.eu\0");
    private static readonly byte[] StandardSqliteHeader = Encoding.ASCII.GetBytes("SQLite format 3\0");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _dataDirectory;
    private readonly DataStoreService _store;
    private readonly LogService _log;

    public string BackupDirectory => Path.Combine(AppContext.BaseDirectory, "backups");

    public DatabaseMigrationService(string dataDirectory, DataStoreService store, LogService log)
    {
        _dataDirectory = dataDirectory;
        _store = store;
        _log = log;
    }

    /// <summary>自动探测本机是否存在原版 MbnSms_zhcn.db</summary>
    public static string? FindDefaultLegacyDatabasePath()
    {
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string[] candidates =
        {
            Path.Combine(roaming, "Mobile Broadband SMS Toolkit", "MbnSms_zhcn.db"),
            Path.Combine(roaming, "Mobile Broadband SMS Toolkit", "MbnSms.db")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>一键备份当前数据库到软件根目录 backups\</summary>
    public string CreateQuickBackup()
    {
        string dir = BackupDirectory;
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch
        {
            dir = Path.Combine(_dataDirectory, "backups");
            Directory.CreateDirectory(dir);
        }
        string fileName = $"WwanSmsBackup_{DateTime.Now:yyyyMMdd_HHmmss}.wwandb.json";
        string path = Path.Combine(dir, fileName);
        ExportNativeBackup(path);
        return path;
    }

    /// <summary>导出为本软件标准 JSON 数据库备份包</summary>
    public void ExportNativeBackup(string destinationPath)
    {
        var bundle = new DatabaseBackupBundle
        {
            ExportedAt = DateTime.Now,
            Messages = _store.Messages.ToList(),
            Contacts = _store.Contacts.ToList()
        };
        File.WriteAllText(destinationPath, JsonSerializer.Serialize(bundle, JsonOptions), new UTF8Encoding(false));
        _log.Info($"[数据库] 已导出本软件备份包: {destinationPath} (短信 {bundle.Messages.Count} 条, 联系人 {bundle.Contacts.Count} 位)");
    }

    /// <summary>导出为原版 MbnSms_zhcn.db 兼容格式（SQLite + "www.black-it.eu\0" 魔术头）</summary>
    public void ExportLegacyDatabase(string destinationPath)
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"wwan_legacy_export_{Guid.NewGuid():N}.db");
        try
        {
            using (var conn = new SqliteConnection($"Data Source={tempFile};Pooling=False"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS [Messages] ([ID] INTEGER PRIMARY KEY AUTOINCREMENT, [Message] TEXT, [Status] INTEGER, [TimeStamp] TIMESHTAMP DEFAULT CURRENT_TIMESTAMP);
CREATE TABLE IF NOT EXISTS [Templates] ([ID] INTEGER PRIMARY KEY AUTOINCREMENT, [Number] TEXT, [Message] TEXT, [TimeStamp] TIMESHTAMP DEFAULT CURRENT_TIMESTAMP);
CREATE TABLE IF NOT EXISTS [Contacts] ([ID] INTEGER PRIMARY KEY AUTOINCREMENT, [Contact] TEXT, [FirstName] TEXT, [MiddleName] TEXT, [FamilyName] TEXT, [Number] TEXT, [Group] TEXT, [Notes] TEXT, [Image] BLOB, [TimeStamp] TIMESHTAMP DEFAULT CURRENT_TIMESTAMP);
";
                cmd.ExecuteNonQuery();

                using var tx = conn.BeginTransaction();

                // 写入短信与草稿
                foreach (var msg in _store.Messages.Where(m => m.Folder != SmsFolder.Templates))
                {
                    int legacyStatus = msg.Folder switch
                    {
                        SmsFolder.Sent => 3,
                        SmsFolder.Drafts => 2,
                        SmsFolder.Inbox => msg.IsUnread ? 0 : 1,
                        _ => 1
                    };

                    var pduList = new List<string>();
                    if (!string.IsNullOrWhiteSpace(msg.RawPdu))
                    {
                        pduList.Add(msg.RawPdu);
                    }
                    else if (!string.IsNullOrWhiteSpace(msg.PhoneNumber))
                    {
                        try
                        {
                            var encoded = PduCodec.EncodeSubmitPdus(msg.PhoneNumber, msg.Body);
                            pduList.AddRange(encoded.Select(p => p.PduHex));
                        }
                        catch
                        {
                            pduList.Add(msg.Body);
                        }
                    }
                    else
                    {
                        pduList.Add(msg.Body);
                    }

                    foreach (var payload in pduList)
                    {
                        using var ins = conn.CreateCommand();
                        ins.Transaction = tx;
                        ins.CommandText = "INSERT INTO [Messages] ([Message], [Status], [TimeStamp]) VALUES ($m, $s, $t);";
                        ins.Parameters.AddWithValue("$m", payload);
                        ins.Parameters.AddWithValue("$s", legacyStatus);
                        ins.Parameters.AddWithValue("$t", msg.Timestamp.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss"));
                        ins.ExecuteNonQuery();
                    }
                }

                // 写入模板
                foreach (var tpl in _store.Messages.Where(m => m.Folder == SmsFolder.Templates))
                {
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO [Templates] ([Number], [Message], [TimeStamp]) VALUES ($n, $m, $t);";
                    ins.Parameters.AddWithValue("$n", tpl.PhoneNumber ?? "");
                    ins.Parameters.AddWithValue("$m", tpl.Body ?? "");
                    ins.Parameters.AddWithValue("$t", tpl.Timestamp.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss"));
                    ins.ExecuteNonQuery();
                }

                // 写入联系人
                foreach (var c in _store.Contacts)
                {
                    using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = "INSERT INTO [Contacts] ([Contact], [FirstName], [MiddleName], [FamilyName], [Number], [Group], [Notes]) VALUES ($c, $fn, $mn, $ln, $num, $g, $notes);";
                    ins.Parameters.AddWithValue("$c", c.DisplayName ?? "");
                    ins.Parameters.AddWithValue("$fn", c.FirstName ?? "");
                    ins.Parameters.AddWithValue("$mn", c.MiddleName ?? "");
                    ins.Parameters.AddWithValue("$ln", c.FamilyName ?? "");
                    ins.Parameters.AddWithValue("$num", c.PhoneNumber ?? "");
                    ins.Parameters.AddWithValue("$g", c.Group ?? "");
                    ins.Parameters.AddWithValue("$notes", c.Notes ?? "");
                    ins.ExecuteNonQuery();
                }

                tx.Commit();
            }

            // 将 SQLite 文件头前 16 字节替换为原版魔术头 "www.black-it.eu\0"
            byte[] bytes = File.ReadAllBytes(tempFile);
            if (bytes.Length >= 16)
                Buffer.BlockCopy(LegacySqliteHeader, 0, bytes, 0, 16);

            File.WriteAllBytes(destinationPath, bytes);
            _log.Info($"[数据库] 已导出原版兼容数据库: {destinationPath}");
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    /// <summary>智能识别并导入数据库（自动兼容原版 MbnSms_zhcn.db、标准 SQLite .db、以及本软件 .wwandb.json）</summary>
    public DatabaseImportResult ImportAuto(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("找不到指定的数据库文件。", filePath);

        byte[] header = new byte[Math.Min(32, new FileInfo(filePath).Length)];
        using (var fs = File.OpenRead(filePath))
            fs.ReadExactly(header, 0, header.Length);

        if (header.Length >= 16 &&
            (header.AsSpan(0, 16).SequenceEqual(LegacySqliteHeader) ||
             header.AsSpan(0, 16).SequenceEqual(StandardSqliteHeader)))
        {
            return ImportLegacySqlite(filePath, header.AsSpan(0, 16).SequenceEqual(LegacySqliteHeader));
        }

        // 尝试作为本软件 JSON 备份包解析
        return ImportNativeJsonBackup(filePath);
    }

    private DatabaseImportResult ImportNativeJsonBackup(string filePath)
    {
        string json = File.ReadAllText(filePath, Encoding.UTF8);
        var bundle = JsonSerializer.Deserialize<DatabaseBackupBundle>(json)
                     ?? throw new InvalidDataException("无法识别的备份文件格式。");

        var result = new DatabaseImportResult { SourceFormat = "WWAN SMS Toolkit 备份包 (.wwandb.json)" };

        foreach (var c in bundle.Contacts)
        {
            if (!_store.Contacts.Any(x => x.DisplayName == c.DisplayName && x.PhoneNumber == c.PhoneNumber))
            {
                _store.Contacts.Add(c);
                result.ImportedContacts++;
            }
            else result.SkippedDuplicates++;
        }

        foreach (var m in bundle.Messages)
        {
            if (_store.AddOrUpdateSms(m))
            {
                if (m.Folder == SmsFolder.Templates) result.ImportedTemplates++;
                else result.ImportedMessages++;
            }
            else result.SkippedDuplicates++;
        }

        _store.SaveContacts();
        _store.SaveMessages();
        _log.Info($"[数据库] 导入本软件备份完成: {result.Summary.Replace('\n', ' ')}");
        return result;
    }

    private DatabaseImportResult ImportLegacySqlite(string filePath, bool hasCustomHeader)
    {
        var result = new DatabaseImportResult
        {
            SourceFormat = hasCustomHeader
                ? "原版 Mobile Broadband SMS Toolkit 数据库 (MbnSms_zhcn.db)"
                : "标准 SQLite 数据库 (.db)"
        };

        string tempFile = Path.Combine(Path.GetTempPath(), $"wwan_legacy_import_{Guid.NewGuid():N}.db");
        try
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            if (hasCustomHeader && bytes.Length >= 16)
                Buffer.BlockCopy(StandardSqliteHeader, 0, bytes, 0, 16);
            File.WriteAllBytes(tempFile, bytes);

            using var conn = new SqliteConnection($"Data Source={tempFile};Mode=ReadOnly;Pooling=False");
            conn.Open();

            var tables = GetTableNames(conn);

            // 1. 先导入 Contacts，这样导入短信时能直接关联联系人姓名
            if (tables.Contains("Contacts", StringComparer.OrdinalIgnoreCase))
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT [Contact], [FirstName], [MiddleName], [FamilyName], [Number], [Group], [Notes] FROM [Contacts];";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var contact = new ContactItem
                    {
                        DisplayName = SafeGetString(reader, 0),
                        FirstName = SafeGetString(reader, 1),
                        MiddleName = SafeGetString(reader, 2),
                        FamilyName = SafeGetString(reader, 3),
                        PhoneNumber = SafeGetString(reader, 4),
                        Group = string.IsNullOrWhiteSpace(SafeGetString(reader, 5)) ? "原版导入" : SafeGetString(reader, 5),
                        Notes = SafeGetString(reader, 6)
                    };
                    if (string.IsNullOrWhiteSpace(contact.DisplayName))
                        contact.DisplayName = contact.PhoneNumber;

                    if (!string.IsNullOrWhiteSpace(contact.PhoneNumber) &&
                        !_store.Contacts.Any(c => c.PhoneNumber == contact.PhoneNumber && c.DisplayName == contact.DisplayName))
                    {
                        _store.Contacts.Add(contact);
                        result.ImportedContacts++;
                    }
                    else
                    {
                        result.SkippedDuplicates++;
                    }
                }
                _store.SaveContacts();
            }

            // 2. 导入 Templates
            if (tables.Contains("Templates", StringComparer.OrdinalIgnoreCase))
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT [Number], [Message], [TimeStamp] FROM [Templates];";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    string num = SafeGetString(reader, 0);
                    string body = SafeGetString(reader, 1);
                    DateTime ts = ParseSqliteTimestamp(SafeGetString(reader, 2));
                    var item = new SmsMessageItem
                    {
                        Folder = SmsFolder.Templates,
                        PhoneNumber = num,
                        Body = body,
                        Timestamp = ts,
                        Status = "模板",
                        Encoding = PduCodec.AnalyzeMessage(body).EncodingName
                    };
                    if (_store.AddOrUpdateSms(item)) result.ImportedTemplates++;
                    else result.SkippedDuplicates++;
                }
            }

            // 3. 导入 Messages（支持 PDU 解码 + 长短信自动合并 + 纯文本兜底）
            if (tables.Contains("Messages", StringComparer.OrdinalIgnoreCase))
            {
                var multipartBuckets = new Dictionary<string, (int Status, DateTime DbTime, List<(int Part, DecodedSmsPdu Pdu, string Raw)> Parts)>();

                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT [Message], [Status], [TimeStamp] FROM [Messages] ORDER BY [ID] ASC;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    string rawMsg = SafeGetString(reader, 0).Trim();
                    int legacyStatus = reader.IsDBNull(1) ? 1 : reader.GetInt32(1);
                    DateTime dbTime = ParseSqliteTimestamp(SafeGetString(reader, 2));

                    if (string.IsNullOrEmpty(rawMsg)) continue;

                    if (LooksLikeHexPdu(rawMsg))
                    {
                        try
                        {
                            var decoded = PduCodec.DecodePdu(rawMsg);
                            if (decoded.IsMultipart && decoded.TotalParts > 1)
                            {
                                string key = $"{legacyStatus}_{decoded.Sender}_{decoded.ConcatRef}_{decoded.TotalParts}";
                                if (!multipartBuckets.TryGetValue(key, out var bucket))
                                {
                                    bucket = (legacyStatus, dbTime, new());
                                    multipartBuckets[key] = bucket;
                                }
                                bucket.Parts.Add((decoded.PartNumber, decoded, rawMsg));
                                continue;
                            }

                            var sms = BuildSmsFromLegacy(decoded, legacyStatus, dbTime, rawMsg);
                            if (_store.AddOrUpdateSms(sms)) result.ImportedMessages++;
                            else result.SkippedDuplicates++;
                            continue;
                        }
                        catch (Exception ex)
                        {
                            _log.Debug($"[数据库] PDU 解析回退为纯文本: {ex.Message}");
                        }
                    }

                    // 非 PDU 兜底作为纯文本导入
                    var fallback = new SmsMessageItem
                    {
                        Folder = MapLegacyFolder(legacyStatus, false),
                        PhoneNumber = "未知号码",
                        Body = rawMsg,
                        Timestamp = dbTime,
                        IsUnread = legacyStatus == 0,
                        Status = MapLegacyStatusText(legacyStatus, false),
                        Encoding = PduCodec.AnalyzeMessage(rawMsg).EncodingName
                    };
                    if (_store.AddOrUpdateSms(fallback)) result.ImportedMessages++;
                    else result.SkippedDuplicates++;
                }

                // 合并长短信分段
                foreach (var bucket in multipartBuckets.Values)
                {
                    var ordered = bucket.Parts.OrderBy(p => p.Part).ToList();
                    var first = ordered[0].Pdu;
                    first.Body = string.Concat(ordered.Select(p => p.Pdu.Body));
                    var sms = BuildSmsFromLegacy(first, bucket.Status, bucket.DbTime, ordered[0].Raw);
                    sms.TotalParts = first.TotalParts;
                    if (_store.AddOrUpdateSms(sms)) result.ImportedMessages++;
                    else result.SkippedDuplicates++;
                }
            }

            _log.Info($"[数据库] 导入原版 SQLite 数据库完成: {result.Summary.Replace('\n', ' ')}");
            return result;
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    private static SmsMessageItem BuildSmsFromLegacy(DecodedSmsPdu decoded, int legacyStatus, DateTime dbTime, string rawPdu)
    {
        DateTime ts = decoded.Timestamp.Year >= 2005 ? decoded.Timestamp : dbTime;
        return new SmsMessageItem
        {
            Folder = MapLegacyFolder(legacyStatus, decoded.IsStatusReport),
            PhoneNumber = decoded.Sender,
            Body = decoded.Body,
            Timestamp = ts,
            IsUnread = legacyStatus == 0,
            Status = MapLegacyStatusText(legacyStatus, decoded.IsStatusReport),
            Encoding = decoded.Encoding,
            TotalParts = decoded.TotalParts,
            RawPdu = rawPdu
        };
    }

    private static SmsFolder MapLegacyFolder(int status, bool isReport)
    {
        if (isReport) return SmsFolder.Reports;
        return status switch
        {
            2 => SmsFolder.Drafts,
            3 => SmsFolder.Sent,
            _ => SmsFolder.Inbox
        };
    }

    private static string MapLegacyStatusText(int status, bool isReport)
    {
        if (isReport) return "送达报告";
        return status switch
        {
            0 => "未读",
            1 => "已读",
            2 => "草稿",
            3 => "已发送",
            _ => "已导入"
        };
    }

    private static bool LooksLikeHexPdu(string s)
    {
        if (s.Length < 16 || s.Length % 2 != 0) return false;
        foreach (char c in s)
        {
            bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!isHex) return false;
        }
        return true;
    }

    private static HashSet<string> GetTableNames(SqliteConnection conn)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table';";
        using var r = cmd.ExecuteReader();
        while (r.Read()) set.Add(r.GetString(0));
        return set;
    }

    private static string SafeGetString(SqliteDataReader r, int idx)
        => r.IsDBNull(idx) ? string.Empty : r.GetString(idx);

    private static DateTime ParseSqliteTimestamp(string text)
    {
        if (DateTime.TryParse(text, out var dt))
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime();
        return DateTime.Now;
    }
}
