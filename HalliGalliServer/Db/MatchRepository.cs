using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MySqlConnector;

namespace HalliGalliServer;

public sealed record MatchRecord(long RoundNo, MatchLog Log, HashSet<int> WinnerIds);

public static class MatchRepository
{
    public static async Task<MatchLog> StartAsync()
    {
        var log = new MatchLog { StartedAt = DateTime.UtcNow };
        await using var conn = await Db.OpenAsync();
        await using var cmd = new MySqlCommand(
            "INSERT INTO matches(started_at,status) VALUES (@start,'playing')", conn);
        cmd.Parameters.AddWithValue("@start", log.StartedAt);
        await cmd.ExecuteNonQueryAsync();
        log.MatchId = cmd.LastInsertedId;
        return log;
    }

    public static async Task AbortAsync(long matchId)
    {
        await using var conn = await Db.OpenAsync();
        await using var cmd = new MySqlCommand(
            "UPDATE matches SET status='aborted',ended_at=UTC_TIMESTAMP(3) WHERE match_id=@id AND status='playing'", conn);
        cmd.Parameters.AddWithValue("@id", matchId);
        await cmd.ExecuteNonQueryAsync();
    }

    public static async Task<long> SaveAsync(MatchRecord match)
    {
        var log = match.Log;
        if (log.Players.Count == 0 || log.EndedAt.Kind != DateTimeKind.Utc || log.EndedAt < log.StartedAt)
            throw new ArgumentException("참가자와 UTC 종료 시각을 확인하세요.");
        await using var conn = await Db.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using var finish = new MySqlCommand("""
            UPDATE matches SET status='finished',ended_at=@end
            WHERE match_id=@id AND status='playing'
            """, conn, tx);
        finish.Parameters.AddWithValue("@end", log.EndedAt);
        finish.Parameters.AddWithValue("@id", log.MatchId);
        if (await finish.ExecuteNonQueryAsync() != 1)
            throw new InvalidOperationException("진행 중인 판이 아닙니다.");
        foreach (var p in log.Players)
        {
            await using var row = new MySqlCommand("""
                INSERT INTO match_players(match_id,user_id,final_card_count,ranking,is_winner)
                VALUES (@id,@user,@cards,@rank,@won)
                """, conn, tx);
            row.Parameters.AddWithValue("@id", log.MatchId);
            row.Parameters.AddWithValue("@user", p.UserId);
            row.Parameters.AddWithValue("@cards", p.FinalCardCount);
            row.Parameters.AddWithValue("@rank", p.Ranking);
            row.Parameters.AddWithValue("@won", match.WinnerIds.Contains(p.UserId));
            await row.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
        return log.MatchId;
    }
}
