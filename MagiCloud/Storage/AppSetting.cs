namespace MagiCloud.Storage;

/// <summary>
/// A single runtime-editable application setting, stored in the storage
/// database so changes take effect without a restart or config file edit.
/// </summary>
public class AppSetting
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}
