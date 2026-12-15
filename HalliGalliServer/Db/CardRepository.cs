using System;

using System.Collections.Generic;

using System.IO;

using System.Threading.Tasks;

using MySqlConnector;

namespace HalliGalliServer;

internal sealed record Card(int CardTypeId, string Fruit, int FruitCount);

internal static class CardRepository
{
    public static async Task<Card[]> LoadDeckAsync()
    {
        await using var conn = await Db.OpenAsync();

        await using var cmd = new MySqlCommand("""
            SELECT c.card_type_id, f.fruit_name, c.fruit_count, c.copies
            FROM card_types c JOIN fruits f USING (fruit_id)
            WHERE f.fruit_name IN ('%','@','#','&')
            """, conn);

        await using var reader = await cmd.ExecuteReaderAsync();

        int[] expected =
        {
            5, 3, 3, 2, 1
        };

        var deck = new List<Card>(56);

        while (await reader.ReadAsync())
        {
            int count = reader.GetInt32(2);

            int copies = reader.GetInt32(3);

            if (count < 1 || count > expected.Length || copies != expected[count - 1])
            {
                throw new InvalidDataException("과일별 카드 매수가 올바르지 않습니다.");
            }

            var card = new Card(reader.GetInt32(0), reader.GetString(1), count);

            for (int i = 0; i < copies; i++) deck.Add(card);
        }
        if (deck.Count != CardTable.Seats * CardTable.HandSize)
        {
            throw new InvalidDataException($"카드 {deck.Count}장. Database/04_seed_cards.sql을 확인하세요.");
        }

        return deck.ToArray();
    }
}
