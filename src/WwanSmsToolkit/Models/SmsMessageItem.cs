using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace WwanSmsToolkit.Models;

public enum SmsFolder
{
    Inbox,
    Sent,
    Outbox,
    Drafts,
    Templates,
    Reports
}

public class SmsMessageItem : INotifyPropertyChanged
{
    private bool _isUnread;
    private bool _isSelected;
    private string _status = string.Empty;

    [JsonIgnore]
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public uint? SimIndex { get; set; }
    public SmsFolder Folder { get; set; } = SmsFolder.Inbox;
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string PhoneNumber { get; set; } = string.Empty;
    public string ContactName { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;

    public bool IsUnread
    {
        get => _isUnread;
        set
        {
            if (_isUnread != value)
            {
                _isUnread = value;
                OnPropertyChanged();
            }
        }
    }

    public string Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsFlashClass0 { get; set; }
    public string Encoding { get; set; } = "UCS2";
    public int TotalParts { get; set; } = 1;
    public string? RawPdu { get; set; }

    public string DisplaySender => string.IsNullOrWhiteSpace(ContactName) ? PhoneNumber : $"{ContactName} ({PhoneNumber})";
    public string DisplayTime => Timestamp.ToString("yyyy-MM-dd HH:mm:ss");
    public string PreviewBody => Body.Replace("\r", " ").Replace("\n", " ");

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
