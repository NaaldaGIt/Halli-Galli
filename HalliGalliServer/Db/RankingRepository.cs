using System.Collections.Generic;

using System.Threading.Tasks;

using MySqlConnector;

namespace HalliGalliServer;

public static class RankingRepository
{
    internal const string Stats = """
        SELECT p.user_id,p.nickname,
               COUNT(CASE WHEN m.status='finished' AND mp.is_winner=1 THEN 1 END) AS wins,
               COUNT(CASE WHEN m.status='finished' THEN 1 END) AS games
        FROM players p LEFT JOIN match_players mp ON p.user_id=mp.user_id
        LEFT JOIN matches m ON m.match_id=mp.match_id
        """;

    internal static PlayerRecord Read(MySqlDataReader r) =>
        new(r.GetInt32(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3));

    public static async Task<List<PlayerRecord>> TopAsync(int n = int.MaxValue)
    {
        await using var conn = await Db.OpenAsync();

        await using var cmd = new MySqlCommand(Stats + " " + """
             GROUP BY p.user_id HAVING games>0
            ORDER BY wins DESC, CAST(p.user_id AS CHAR) DESC LIMIT @n
            """, conn);

        cmd.Parameters.AddWithValue("@n", n);

        await using var reader = await cmd.ExecuteReaderAsync();

        var rows = new List<PlayerRecord>();

        while (await reader.ReadAsync()) rows.Add(Read(reader));

        return rows;
    }
}
