using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Channels;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace HalliGalliServer;

internal sealed class CardTable
{
    public const int Seats = 4, HandSize = 14;

    // 입퇴장, 카드 공개, 종 판정을 한 큐에서 처리해 공개 도중 판정하지 않는다.
    private enum Command { Join, Leave, Input }
    private record Entry(ClientSession Player, Command Action, string? Json, long Order, long Ticks, DateTime ReceivedAt);
    private record Input(int Type, long? MatchId, long? BoardVersion, long? ClientTimestamp);
    private readonly Channel<Entry> _changes = Channel.CreateUnbounded<Entry>(new() { SingleReader = true });
    private readonly object _receipt = new();
    private long _order;
    private long _version;
    private readonly List<Card> _pile = new(Seats * HandSize);
    private readonly List<ClientSession> _players = new();
    private readonly Dictionary<ClientSession, Queue<Card>> _hands = new();
    private MatchLog? _match;
    private readonly Card?[] _visible = new Card?[Seats];
    private int _turn = -1;

    public void Join(ClientSession player) => Enqueue(player, Command.Join);
    public void Leave(ClientSession player) => Enqueue(player, Command.Leave);
    public void Receive(ClientSession player, string json) => Enqueue(player, Command.Input, json);

    private void Enqueue(ClientSession player, Command command, string? json = null)
    {
        // JSON 파싱 전에 시각과 순번을 함께 확정한다. 같은 틱에도 큐의 순서는 역전되지 않는다.
        lock (_receipt)
        {
            long ticks = Stopwatch.GetTimestamp();
            _changes.Writer.TryWrite(new Entry(player, command, json, ++_order, ticks, DateTime.UtcNow));
        }
    }

    public async Task RunAsync()
    {
        await foreach (var entry in _changes.Reader.ReadAllAsync())
        {
            var player = entry.Player;
            try
            {
                if (entry.Action == Command.Input)
                {
                    Input? input;
                    try { input = JsonConvert.DeserializeObject<Input>(entry.Json!); }
                    catch (JsonException) { continue; }
                    if (input?.Type == PacketType.BELL) await CheckBellAsync(entry, input);
                    else if (input?.Type == PacketType.REVEAL) await RevealAsync(player);
                    continue;
                }
                bool join = entry.Action == Command.Join;
                if (join) _players.Add(player);
                else _players.Remove(player);
                if (_match != null && _hands.ContainsKey(player) && !join)
                {
                    var log = _match;
                    long id = log.MatchId;
                    log.EndedAt = DateTime.UtcNow;
                    log.Players = _hands.Select(pair => new LogPlayer
                    {
                        UserId = pair.Key.DbPlayerId, Nickname = pair.Key.Nickname,
                        FinalCardCount = pair.Value.Count
                    }).ToList();
                    _match = null;
                    _hands.Clear();
                    _pile.Clear();
                    Array.Clear(_visible);
                    _turn = -1;
                    await MatchRepository.AbortAsync(id);
                    if (MongoStore.IsAvailable)
                    {
                        try { await MatchLogRepository.InsertAsync(log); }
                        catch (Exception ex) { Console.WriteLine($"[Mongo] 판 {id} 기록 실패: {ex.Message}"); }
                    }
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
                    _version = 0;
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

    private async Task CheckBellAsync(Entry entry, Input input)
    {
        var player = entry.Player;
        if (_match == null || !_hands.TryGetValue(player, out var hand))
        {
            await NotifyAsync(new[] { player }, "참가 중인 게임이 없습니다.");
            return;
        }

        if (hand.Count == 0 || _turn < 0)
        {
            await NotifyAsync(new[] { player }, hand.Count == 0 ? "탈락한 플레이어는 종을 칠 수 없습니다." : "마지막 생존자가 결정되었습니다.");
            return;
        }

        var judgement = new LogEvent
        {
            Seq = _match.Events.Count + 1, Type = "action_judged", Action = "bell",
            UserId = player.DbPlayerId, ClientTimestamp = input.ClientTimestamp,
            ReceivedAt = entry.ReceivedAt, ServerTicks = entry.Ticks, InputOrder = entry.Order,
            BoardVersion = input.BoardVersion, CardDelta = 0, CardCountAfter = hand.Count,
            ElapsedMs = (long)(entry.ReceivedAt - _match.StartedAt).TotalMilliseconds
        };
        _match.Events.Add(judgement);
        if (input.MatchId != _match.MatchId || input.BoardVersion != _version)
        {
            judgement.Result = "stale";
            await NotifyAsync(new[] { player }, "이미 공개 상태가 바뀌어 종 입력이 무효입니다.");
            return;
        }

        // 판정에는 맨 위 카드만, 지급에는 덮인 카드까지 포함한다.
        var matches = _visible.OfType<Card>()
            .GroupBy(card => card.Fruit)
            .Where(group => group.Sum(card => card.FruitCount) == 5)
            .Select(group => group.Key)
            .ToArray();
        if (matches.Length == 0)
        {
            judgement.Result = "fail";
            int seat = _players.IndexOf(player);
            int before = hand.Count;
            for (int offset = 1; offset < Seats && hand.Count > 0; offset++)
            {
                var recipient = _players[(seat + offset) % Seats];
                var target = _hands[recipient];
                if (target.Count == 0) continue;
                var card = hand.Dequeue();
                target.Enqueue(card);
                _match.Events.Add(new LogEvent
                {
                    Seq = _match.Events.Count + 1, Type = "penalty_received",
                    ElapsedMs = judgement.ElapsedMs, UserId = recipient.DbPlayerId,
                    CardTypeId = card.CardTypeId, CardDelta = 1, CardCountAfter = target.Count
                });
            }
            judgement.CardDelta = hand.Count - before;
            judgement.CardCountAfter = hand.Count;
            _version++;
            string message = $"[종 판정 실패] {player.Nickname} · 다른 생존자에게 총 {before - hand.Count}장 지급";
            if (hand.Count == 0) message += " · " + Eliminate(player);
            await BroadcastTableAsync(PacketType.TABLE_STATE, message);
            return;
        }

        var won = _pile.ToArray();
        Random.Shared.Shuffle(won);
        foreach (var card in won) hand.Enqueue(card);
        _pile.Clear();
        Array.Clear(_visible);
        _version++;
        judgement.Result = "success";
        judgement.CardDelta = won.Length;
        judgement.CardCountAfter = hand.Count;
        await BroadcastTableAsync(PacketType.TABLE_STATE,
            $"[종 판정 성공] {player.Nickname} · {string.Join(", ", matches)} 합계 5개 · {won.Length}장 획득");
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
            await NotifyAsync(new[] { player }, hand.Count == 0 ? "탈락한 플레이어는 카드를 낼 수 없습니다." : "마지막 생존자가 결정되었습니다.");
            return;
        }
        if (_players[_turn] != player)
        {
            await NotifyAsync(new[] { player }, "내 차례가 아닙니다.");
            return;
        }

        var card = hand.Dequeue();
        _pile.Add(card);
        _version++;
        _visible[_turn] = card;
        _match.Events.Add(new LogEvent
        {
            Seq = _match.Events.Count + 1, Type = "card_reveal",
            ElapsedMs = (long)(DateTime.UtcNow - _match.StartedAt).TotalMilliseconds,
            UserId = player.DbPlayerId, CardTypeId = card.CardTypeId,
            CardDelta = -1, CardCountAfter = hand.Count
        });

        string? message = null;
        if (hand.Count == 0) message = Eliminate(player);
        else AdvanceTurn();
        await BroadcastTableAsync(PacketType.TABLE_STATE, message);
    }

    // 빈 큐는 탈락 상태다. 탈락자의 마지막 공개 카드는 종 성공 전까지 유지한다.
    private string Eliminate(ClientSession player)
    {
        var log = _match!;
        log.Events.Add(new LogEvent
        {
            Seq = log.Events.Count + 1, Type = "player_eliminated",
            ElapsedMs = (long)(DateTime.UtcNow - log.StartedAt).TotalMilliseconds,
            UserId = player.DbPlayerId, CardCountAfter = 0
        });
        if (_hands.Values.Count(hand => hand.Count > 0) == 1) _turn = -1;
        else if (_players[_turn] == player) AdvanceTurn();
        return $"{player.Nickname} 탈락";
    }

    private void AdvanceTurn()
    {
        for (int offset = 1; offset < Seats; offset++)
        {
            int next = (_turn + offset) % Seats;
            if (_hands[_players[next]].Count == 0) continue;
            _turn = next;
            return;
        }
        _turn = -1;
    }

    private Task BroadcastTableAsync(int type, string? message = null)
    {
        var seats = _players.Take(Seats).ToArray();
        var rows = seats.Select((s, i) => new
        {
            s.PlayerId, s.Nickname,
            Face = _visible[i] is Card c ? new string(c.Fruit[0], c.FruitCount) : "",
            Remaining = _hands[s].Count, Eliminated = _hands[s].Count == 0
        }).ToArray();
        return Task.WhenAll(seats.Select(s => s.SendAsync(new
        {
            Type = type, _match!.MatchId, BoardVersion = _version, Message = message,
            PlayerCount = Seats, CardCount = _hands[s].Count,
            TurnPlayerId = _turn < 0 ? 0 : seats[_turn].PlayerId, Players = rows,
            LastSurvivor = _turn < 0 ? seats.Single(p => _hands[p].Count > 0).Nickname : null
        })));
    }

    private static Task NotifyAsync(IEnumerable<ClientSession> players, string message) =>
        Task.WhenAll(players.Select(s => s.SendAsync(new NoticePacket
        {
            Type = PacketType.TABLE_NOTICE, Message = message
        })));
}
