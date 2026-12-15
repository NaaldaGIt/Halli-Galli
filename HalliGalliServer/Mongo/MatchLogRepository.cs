using System.Collections.Generic;

using System.Threading.Tasks;

using MongoDB.Driver;

namespace HalliGalliServer;

public static class MatchLogRepository
{
    public static Task<long> CountAsync() =>
        MongoStore.Logs.CountDocumentsAsync(FilterDefinition<MatchLog>.Empty);

    public static async Task InsertAsync(MatchLog log)
    {
        try
        {
            await MongoStore.Logs.InsertOneAsync(log);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            var existing = await FindByMatchIdAsync(log.MatchId);

            if (existing == null || existing.Id != log.Id)
            {
                throw;
            }
        }
    }

    public static async Task<MatchLog?> FindByMatchIdAsync(long matchId) =>
        await MongoStore.Logs.Find(x => x.MatchId == matchId).FirstOrDefaultAsync();

    public static Task<List<MatchLog>> RecentAsync(int userId, int count) =>
        MongoStore.Logs.Find(Builders<MatchLog>.Filter.Eq("players.user_id", userId))
            .SortByDescending(x => x.EndedAt).Limit(count).ToListAsync();
}
