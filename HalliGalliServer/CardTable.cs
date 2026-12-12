using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace HalliGalliServer;

internal sealed class CardTable
{
    public const int Seats = 4, HandSize = 14;

    // 입퇴장과 카드 공개는 같은 큐에서 순서대로 처리한다.
    private enum Command { Join, Leave, Reveal }
    private readonly Channel<(ClientSession Player, Command Action)> _changes =
        Channel.CreateUnbounded<(ClientSession, Command)>(new() { SingleReader = true });
    private readonly List<ClientSession> _players = new();
    private readonly Dictionary<ClientSession, Queue<Card>> _hands = new();
    private MatchLog? _match;
    private readonly Card?[] _visible = new Card?[Seats];
    private int _turn = -1;

    public void Join(ClientSession player) => _changes.Writer.TryWrite((player, Command.Join));
    public void Leave(ClientSession player) => _changes.Writer.TryWrite((player, Command.Leave));
    public void Reveal(ClientSession player) => _changes.Writer.TryWrite((player, Command.Reveal));

    public async Task RunAsync()
    {
        await foreach (var (player, action) in _changes.Reader.ReadAllAsync())
        {
            try
            {
                if (action == Command.Reveal)
                {
                    await RevealAsync(player);
                    continue;
                }
                bool join = action == Command.Join;
                if (join) _players.Add(player);
                else _players.Remove(player);
                if (_match != null && _hands.ContainsKey(player) && !join)
                {
                    long id = _match.MatchId;
                    _match = null;
                    _hands.Clear();
                    Array.Clear(_visible);
                    _turn = -1;
                    await MatchRepository.AbortAsync(id);
                    Console.WriteLine($"[중단] 판 {id} · 참가자 퇴장");
                    await NotifyAsync(_players, "참가자가 나가 경기를 중단했습니다.");
                }
                if (_match == null && _players.Count >= Seats)
                {
                    var seats = _players.Take(Seats).ToArray();
                    var deck = await CardRepository.LoadDeckAsync();
                    if (seats.Any(s => !s.LoggedIn)) continue;
                    Random.Shared.Shuffle(deck);
                    _match = await MatchRepository.StartAsync();
                    _turn = 0;
                    for (int i = 0; i < Seats; i++)
                        _hands.Add(seats[i], new Queue<Card>(deck.AsSpan(i * HandSize, HandSize).ToArray()));

                    Console.WriteLine($"[시작] 판 {_match.MatchId} · " +
                        string.Join(", ", seats.Select(s => $"{s.Nickname} {_hands[s].Count}장")));
                    await BroadcastTableAsync(PacketType.CARDS_DEALT);
                }
                if (_match == null)
                    await NotifyAsync(_players, $"게임 대기 중 ({_players.Count}/{Seats}명)");
                else if (join && !_hands.ContainsKey(player))
                    await NotifyAsync(new[] { player }, "게임 진행 중입니다. 빈자리를 기다립니다.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[게임] {ex.Message}");
                await NotifyAsync(_players, "경기 상태 변경 실패. 서버의 DB 설정을 확인하세요.");
            }
        }
    }

    private async Task RevealAsync(ClientSession player)
    {
        if (!player.LoggedIn) return;
        if (_match == null || !_hands.TryGetValue(player, out var hand))
        {
            await NotifyAsync(new[] { player }, "참가 중인 게임이 없습니다.");
            return;
        }
        if (hand.Count == 0 || _turn < 0)
        {
            await NotifyAsync(new[] { player }, "뒤집을 카드가 없습니다.");
            return;
        }
        if (_players[_turn] != player)
        {
            await NotifyAsync(new[] { player }, "내 차례가 아닙니다.");
            return;
        }

        var card = hand.Dequeue();
        _visible[_turn] = card;
        _match.Events.Add(new LogEvent
        {
            Seq = _match.Events.Count + 1, Type = "card_reveal",
            ElapsedMs = (long)(DateTime.UtcNow - _match.StartedAt).TotalMilliseconds,
            UserId = player.DbPlayerId, CardTypeId = card.CardTypeId,
            CardDelta = -1, CardCountAfter = hand.Count
        });

        int previous = _turn;
        _turn = -1;
        for (int offset = 1; offset <= Seats; offset++)
        {
            int next = (previous + offset) % Seats;
            if (_hands[_players[next]].Count == 0) continue;
            _turn = next;
            break;
        }
        await BroadcastTableAsync(PacketType.TABLE_STATE);
    }

    private Task BroadcastTableAsync(int type)
    {
        var seats = _players.Take(Seats).ToArray();
        var rows = seats.Select((s, i) => new
        {
            s.PlayerId, s.Nickname,
            Face = _visible[i] is Card c ? new string(c.Fruit[0], c.FruitCount) : "",
            Remaining = _hands[s].Count
        }).ToArray();
        return Task.WhenAll(seats.Select(s => s.SendAsync(new
        {
            Type = type, _match!.MatchId, PlayerCount = Seats, CardCount = _hands[s].Count,
            TurnPlayerId = _turn < 0 ? 0 : seats[_turn].PlayerId, Players = rows
        })));
    }

    private static Task NotifyAsync(IEnumerable<ClientSession> players, string message) =>
        Task.WhenAll(players.Select(s => s.SendAsync(new NoticePacket
        {
            Type = PacketType.TABLE_NOTICE, Message = message
        })));
}
