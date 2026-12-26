using System;

namespace MagiCloud.Db;

/// <summary>
/// A file-encryption key stored in the identity database. The highest
/// version encrypts new files; older versions are retained until every
/// file encrypted with them has been re-encrypted.
/// </summary>
public class EncryptionKeyRecord
{
    public int Version { get; set; }
    public string Key { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
}
