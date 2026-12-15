using System;

using System.Collections.Generic;

using System.Linq;

using System.Threading.Tasks;

using MySqlConnector;

namespace HalliGalliServer;

public sealed record MatchRecord(long RoundNo, MatchLog Log, HashSet<int> WinnerIds);

public static class MatchRepository
{
    public static async Task<MatchLog> StartAsync()
    {
        // MySQL DATETIME(3)과 MongoDB Date의 정밀도를 일치시킨다.
        var log = new MatchLog
        {
            StartedAt = DateTimeOffset.FromUnixTimeMilliseconds(
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).UtcDateTime
        };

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
        {
            throw new ArgumentException("참가자와 UTC 종료 시각을 확인하세요.");
        }

        await using var conn = await Db.OpenAsync();

        await using var tx = await conn.BeginTransactionAsync();

        await using var finish = new MySqlCommand("""
            UPDATE matches SET status='finished',ended_at=@end
            WHERE match_id=@id AND started_at=@start AND status='playing'
            """, conn, tx);

        finish.Parameters.AddWithValue("@end", log.EndedAt);

        finish.Parameters.AddWithValue("@id", log.MatchId);

        finish.Parameters.AddWithValue("@start", log.StartedAt);

        if (await finish.ExecuteNonQueryAsync() != 1)
        {
            // 커밋 직후 연결이 끊겨도 같은 경기의 결과만 성공으로 인정한다.
            await using var check = new MySqlCommand("""
                SELECT user_id, final_card_count, ranking, is_winner
                FROM matches JOIN match_players USING(match_id)
                WHERE match_id=@id AND started_at=@start AND status='finished'
                """, conn, tx);

            check.Parameters.AddWithValue("@id", log.MatchId);

            check.Parameters.AddWithValue("@start", log.StartedAt);

            var remaining = log.Players.ToDictionary(p => p.UserId);

            await using var reader = await check.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                if (remaining.Remove(reader.GetInt32(0), out var p) == false ||
                    reader.GetInt32(1) != p.FinalCardCount || reader.GetInt32(2) != p.Ranking ||
                    reader.GetBoolean(3) != match.WinnerIds.Contains(p.UserId))
                {
                    throw new InvalidOperationException("이미 저장된 참가 결과가 다릅니다.");
                }
            }
            if (remaining.Count != 0)
            {
                throw new InvalidOperationException("경기 번호 또는 시작 시각이 다릅니다.");
            }

            return log.MatchId;
        }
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
