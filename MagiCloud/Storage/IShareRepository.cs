using System.Collections.Generic;
using System.Threading.Tasks;

namespace MagiCloud.Storage;

public interface IShareRepository
{
    Task<List<ShareGrant>> GetGrantsForItemAsync(string itemId);

    /// <summary>Grants for any of the given items, in one query.</summary>
    Task<List<ShareGrant>> GetGrantsForItemsAsync(IEnumerable<string> itemIds);

    Task<HashSet<string>> GetGrantItemIdsAsync(IEnumerable<string> itemIds);
    Task<bool> HasGrantAsync(string itemId, string granteeUserId);
    Task<List<string>> GetGrantedItemIdsAsync(string granteeUserId);
    Task GrantAsync(string itemId, string itemType, string ownerUserId, string granteeUserId, string sharedByEmail);
    Task RevokeAsync(string itemId, string granteeUserId);
}
