namespace MagiCloud.Storage;

/// <summary>
/// A read-only share of a single file or folder from its owner to another
/// user. Sharing is always per-item: a folder share covers the folder and
/// its current descendants, snapshotted at grant time by walking the
/// tree, so later additions are not automatically included.
/// </summary>
public class ShareGrant
{
    public string ItemId { get; set; } = string.Empty;
    public string ItemType { get; set; } = string.Empty;
    public string GranteeUserId { get; set; } = string.Empty;
    public string OwnerUserId { get; set; } = string.Empty;
    public string SharedByEmail { get; set; } = string.Empty;
}
