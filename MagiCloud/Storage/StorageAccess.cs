using MagiCommon.Models;
using System;
using System.Collections.Generic;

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

    /// <summary>
    /// Whether <paramref name="userId"/> may view an item, treating anything that
    /// is not denied as viewable: the owner always may, as may anyone the item is
    /// public to or holds an entry in <paramref name="grantedIds"/> for.
    /// </summary>
    public static bool CanView(string userId, ElasticObject toCheck, HashSet<string> grantedIds)
        => !toCheck.IsDeleted
            && DetermineAccessForUser(userId, toCheck, grantedIds.Contains(toCheck.Id))
               is not FileAccessResult.NotPermitted;
}