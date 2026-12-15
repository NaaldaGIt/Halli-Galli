using System;

using System.Threading.Tasks;

using MySqlConnector;

namespace HalliGalliServer;

public record PlayerRecord(int Id, string Nickname, int Wins, int GamesPlayed);

public static class PlayerRepository
{
    public static async Task<PlayerRecord> LoginAsync(string nickname)
    {
        await using var conn = await Db.OpenAsync();

        // UNIQUE(nickname)이 동시 가입을 직렬화한다. 기존 계정의 이름과 생성 시각은 유지한다.
        await using var create = new MySqlCommand("""
            INSERT INTO players(nickname,created_at) VALUES (@nick,UTC_TIMESTAMP(3))
            ON DUPLICATE KEY UPDATE user_id=user_id
            """, conn);

        create.Parameters.AddWithValue("@nick", nickname);

        await create.ExecuteNonQueryAsync();

        return await FindAsync(conn, nickname)
            ?? throw new InvalidOperationException("등록된 플레이어를 찾지 못했습니다.");
    }

    public static async Task<PlayerRecord?> FindByNicknameAsync(string nickname)
    {
        await using var conn = await Db.OpenAsync();

        return await FindAsync(conn, nickname);
    }

    private static async Task<PlayerRecord?> FindAsync(MySqlConnection conn, string nickname)
    {
        await using var cmd = new MySqlCommand(RankingRepository.Stats +
            " WHERE p.nickname=@nick GROUP BY p.user_id", conn);

        cmd.Parameters.AddWithValue("@nick", nickname);

        await using var r = await cmd.ExecuteReaderAsync();

        return await r.ReadAsync() ? RankingRepository.Read(r) : null;
    }
}
