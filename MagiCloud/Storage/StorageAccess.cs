using MagiCommon.Models;
using System;

namespace MagiCloud.Storage;

public static class StorageAccess
{
    public static FileAccessResult DetermineAccessForUser(string userId, ElasticObject toCheck)
    {
        if (string.Equals(toCheck.UserId, userId, StringComparison.Ordinal))
        {
            return FileAccessResult.FullAccess;
        }
        else if (toCheck.IsPublic)
        {
            return FileAccessResult.ReadOnly;
        }
        return FileAccessResult.NotPermitted;
    }

    /// <summary>
    /// Same as <see cref="DetermineAccessForUser"/> but also grants read-only
    /// access when the user holds a <see cref="ShareGrant"/> for the item.
    /// </summary>
    public static FileAccessResult DetermineAccessForUser(string userId, ElasticObject toCheck, bool hasShareGrant)
    {
        if (string.Equals(toCheck.UserId, userId, StringComparison.Ordinal))
        {
            return FileAccessResult.FullAccess;
        }
        else if (toCheck.IsPublic || hasShareGrant)
        {
            return FileAccessResult.ReadOnly;
        }
        return FileAccessResult.NotPermitted;
    }
}