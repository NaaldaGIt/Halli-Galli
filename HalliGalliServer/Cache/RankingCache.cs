using System;

using System.Linq;

using System.Threading;

using System.Threading.Tasks;

using StackExchange.Redis;

namespace HalliGalliServer;

public static class RankingCache
{
    public const string KEY = "fruitgame:rank:wins";

    private static readonly SemaphoreSlim Writer = new(1);

    public static async Task<int?> RankOfAsync(int userId)
    {
        var pos = await RedisCache.Db0.SortedSetRankAsync(KEY, userId.ToString(), Order.Descending);

        return (int?)pos + 1;
    }

    public static Task<SortedSetEntry[]> TopAsync(int n) =>
        RedisCache.Db0.SortedSetRangeByRankWithScoresAsync(KEY, 0, n-1, Order.Descending);

    public static Task<long> CountAsync() => RedisCache.Db0.SortedSetLengthAsync(KEY);

    public static async Task EnsureFilledAsync(string reason)
    {
        try
        {
            await RebuildAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Redis] {reason} 랭킹 동기화 실패: {ex.Message}");
        }
    }

    public static async Task<int> RebuildAsync()
    {
        await Writer.WaitAsync();

        try
        {
            var rows = await RankingRepository.TopAsync();

            var tx = RedisCache.Db0.CreateTransaction();

            var clear = tx.KeyDeleteAsync(KEY);

            var entries = rows.Select(p => new SortedSetEntry(p.Id.ToString(), p.Wins)).ToArray();

            var add = entries.Length == 0 ? Task.FromResult(0L) : tx.SortedSetAddAsync(KEY, entries);

            if (await tx.ExecuteAsync() == false)
            {
                throw new InvalidOperationException("랭킹 갱신 실패");
            }

            await Task.WhenAll(clear, add);

            return entries.Length;
        }
        finally
        {
            Writer.Release();
        }
    }
}
