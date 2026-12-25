namespace WwanSmsToolkit.Models;

public class ContactItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string DisplayName { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string MiddleName { get; set; } = string.Empty;
    public string FamilyName { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public string Group { get; set; } = "默认";
    public string Notes { get; set; } = string.Empty;
}
