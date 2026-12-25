using System.IO;
using System.Text;
using System.Text.Json;
using WwanSmsToolkit.Models;

namespace WwanSmsToolkit.Services;

public class DataStoreService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _smsPath;
    private readonly string _contactsPath;
    private readonly LogService _log;

    public List<SmsMessageItem> Messages { get; private set; } = new();
    public List<ContactItem> Contacts { get; private set; } = new();

    public event Action? DataChanged;

    public DataStoreService(string dataDirectory, LogService log)
    {
        _log = log;
        Directory.CreateDirectory(dataDirectory);
        _smsPath = Path.Combine(dataDirectory, "messages.json");
        _contactsPath = Path.Combine(dataDirectory, "contacts.json");
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(_smsPath))
                Messages = JsonSerializer.Deserialize<List<SmsMessageItem>>(File.ReadAllText(_smsPath)) ?? new();
            if (File.Exists(_contactsPath))
                Contacts = JsonSerializer.Deserialize<List<ContactItem>>(File.ReadAllText(_contactsPath)) ?? new();
        }
        catch (Exception ex)
        {
            _log.Error($"加载本地数据失败: {ex.Message}");
        }
        ResolveContactNames();
    }

    public void SaveMessages()
    {
        try
        {
            File.WriteAllText(_smsPath, JsonSerializer.Serialize(Messages, JsonOptions));
        }
        catch (Exception ex)
        {
            _log.Error($"保存短信数据失败: {ex.Message}");
        }
        DataChanged?.Invoke();
    }

    public void SaveContacts()
    {
        ResolveContactNames();
        try
        {
            File.WriteAllText(_contactsPath, JsonSerializer.Serialize(Contacts, JsonOptions));
        }
        catch (Exception ex)
        {
            _log.Error($"保存通讯录失败: {ex.Message}");
        }
        DataChanged?.Invoke();
    }

    public bool AddOrUpdateSms(SmsMessageItem item)
    {
        // 去重：按 SimIndex 或 (Folder + PhoneNumber + Timestamp + Body)
        bool exists = Messages.Any(m =>
            (item.SimIndex.HasValue && m.SimIndex == item.SimIndex && m.Folder == item.Folder) ||
            (m.Folder == item.Folder && m.PhoneNumber == item.PhoneNumber &&
             Math.Abs((m.Timestamp - item.Timestamp).TotalSeconds) < 3 && m.Body == item.Body));

        if (exists) return false;

        item.ContactName = FindContactName(item.PhoneNumber);
        Messages.Insert(0, item);
        SaveMessages();
        return true;
    }

    public void DeleteSms(SmsMessageItem item)
    {
        Messages.Remove(item);
        SaveMessages();
    }

    public void UpsertContact(ContactItem contact)
    {
        var existing = Contacts.FirstOrDefault(c => c.Id == contact.Id);
        if (existing != null)
        {
            existing.DisplayName = contact.DisplayName;
            existing.FirstName = contact.FirstName;
            existing.MiddleName = contact.MiddleName;
            existing.FamilyName = contact.FamilyName;
            existing.PhoneNumber = contact.PhoneNumber;
            existing.Group = contact.Group;
            existing.Notes = contact.Notes;
        }
        else
        {
            Contacts.Add(contact);
        }
        SaveContacts();
    }

    public void DeleteContact(ContactItem contact)
    {
        Contacts.Remove(contact);
        SaveContacts();
    }

    public string FindContactName(string phoneNumber)
    {
        if (string.IsNullOrWhiteSpace(phoneNumber)) return string.Empty;
        string clean = NormalizeNumber(phoneNumber);
        var match = Contacts.FirstOrDefault(c =>
        {
            string cn = NormalizeNumber(c.PhoneNumber);
            return !string.IsNullOrEmpty(cn) && (cn == clean || clean.EndsWith(cn) || cn.EndsWith(clean));
        });
        return match?.DisplayName ?? string.Empty;
    }

    private void ResolveContactNames()
    {
        foreach (var msg in Messages)
            msg.ContactName = FindContactName(msg.PhoneNumber);
    }

    private static string NormalizeNumber(string num) => new(num.Where(char.IsDigit).ToArray());

    public void ExportSmsToCsv(string filePath, string delimiter = ",")
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(delimiter, "ID", "分类", "时间", "号码", "联系人", "状态", "内容"));
        foreach (var m in Messages)
        {
            sb.AppendLine(string.Join(delimiter,
                Escape(m.Id), Escape(m.Folder.ToString()), Escape(m.DisplayTime),
                Escape(m.PhoneNumber), Escape(m.ContactName), Escape(m.Status), Escape(m.Body)));
        }
        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
    }

    public void ExportContactsToCsv(string filePath, string delimiter = ",")
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(delimiter, "显示名称", "名字", "中间名", "姓氏", "号码", "分组", "备注"));
        foreach (var c in Contacts)
        {
            sb.AppendLine(string.Join(delimiter,
                Escape(c.DisplayName), Escape(c.FirstName), Escape(c.MiddleName),
                Escape(c.FamilyName), Escape(c.PhoneNumber), Escape(c.Group), Escape(c.Notes)));
        }
        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
    }

    public int ImportContactsFromCsv(string filePath, string delimiter = ",")
    {
        int imported = 0;
        var lines = File.ReadAllLines(filePath, Encoding.UTF8);
        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var parts = lines[i].Split(delimiter);
            if (parts.Length >= 5)
            {
                Contacts.Add(new ContactItem
                {
                    DisplayName = Unescape(parts[0]),
                    FirstName = Unescape(parts[1]),
                    MiddleName = Unescape(parts[2]),
                    FamilyName = Unescape(parts[3]),
                    PhoneNumber = Unescape(parts[4]),
                    Group = parts.Length > 5 ? Unescape(parts[5]) : "导入",
                    Notes = parts.Length > 6 ? Unescape(parts[6]) : ""
                });
                imported++;
            }
        }
        if (imported > 0) SaveContacts();
        return imported;
    }

    private static string Escape(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
    private static string Unescape(string s) => s.Trim().Trim('"').Replace("\"\"", "\"");
}
