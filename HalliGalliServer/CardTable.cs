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
    private enum Command
    {
        Join, Leave, Input, Wake, SaveUpdated
    }
    private const int TurnSeconds = 10, ReadySeconds = 20;

    // 턴과 재경기 대기는 동시에 존재하지 않는다. 마감 시각은 큐 소비자만 변경한다.
    private long _deadline;

    private void SetDeadline(ClientSession player, int seconds)
    {
        _deadline = Stopwatch.GetTimestamp() + seconds * Stopwatch.Frequency;

        _ = WakeAsync(player, _deadline);
    }

    private async Task WakeAsync(ClientSession player, long deadline)
    {
        long remaining;

        while ((remaining = deadline - Stopwatch.GetTimestamp()) > 0)
            await Task.Delay((int)Math.Ceiling(remaining * 1000.0 / Stopwatch.Frequency));

        Enqueue(player, Command.Wake);
    }
    private record Entry(ClientSession Player, Command Action, string? Json, long Order, long Ticks, DateTime ReceivedAt,
        SaveStatus? Status = null, long? SavedId = null);

    private record Input(int Type, long? MatchId, long? BoardVersion, long? ClientTimestamp);

    private readonly Channel<Entry> _changes = Channel.CreateUnbounded<Entry>(new()
    {
        SingleReader = true
    });

    private readonly object _receipt = new();

    private long _order;

    private long _version;

    private readonly List<Card> _pile = new(Seats * HandSize);

    private readonly List<ClientSession> _players = new();

    // 접속 대기열과 달리 경기 좌석은 판이 끝날 때까지 고정한다.
    private ClientSession[] _seats = Array.Empty<ClientSession>();

    private readonly Dictionary<ClientSession, Queue<Card>> _hands = new();

    private readonly Dictionary<int, int> _places = new();

    private readonly SaveQueue _saves = new();

    private readonly HashSet<ClientSession> _ready = new();

    private long? _finishedId;

    private record FinalResult(MatchLog Log, ClientSession[] Seats, ClientSession Winner, string? Message);

    private FinalResult? _pendingResult;

    private long _readyAfter;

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
        _saves.Updated += (id, status) =>
        {
            lock (_receipt)
            {
                if (_pendingResult is
                {
                }
                    result && result.Log.MatchId == id)
                {
                    _changes.Writer.TryWrite(new Entry(result.Winner, Command.SaveUpdated, null, ++_order,
                        Stopwatch.GetTimestamp(), DateTime.UtcNow, status, id));
                }
            }
        };

        _ = _saves.RunAsync();

        await foreach (var entry in _changes.Reader.ReadAllAsync())
        {
            var player = entry.Player;

            try
            {
                // 이전 턴의 알림은 현재 마감에 영향을 주지 않는다. 입력은 수신 시각 순으로 판정한다.
                if (_deadline != 0 && entry.Ticks >= _deadline)
                {
                    _deadline = 0;

                    if (_match != null)
                    {
                        await RevealAsync(_seats[_turn], automatic: true);
                    }
                    else if (_finishedId != null)
                    {
                        await StartIfReadyAsync(countdownExpired: true);
                    }
                }
                if (entry.Action == Command.Wake)
                {
                    continue;
                }

                if (entry.Action == Command.SaveUpdated)
                {
                    if (_pendingResult is
                    {
                    }
                        pending && _finishedId == entry.SavedId)
                    {
                        await SendResultsAsync(pending, entry.Status!, update: true);
                    }

                    continue;
                }
                if (entry.Action == Command.Input)
                {
                    Input? input;

                    try
                    {
                        input = JsonConvert.DeserializeObject<Input>(entry.Json!);
                    }
                    catch (JsonException)
                    {
                        continue;
                    }
                    if (input?.Type == PacketType.READY)
                    {
                        if (_finishedId != null && input.MatchId == _finishedId && entry.Order > _readyAfter
                            && player.LoggedIn && _players.Take(Seats).Contains(player) && _ready.Add(player))
                        {
                            await StartIfReadyAsync();
                        }
                    }
                    else if (input?.Type == PacketType.BELL)
                    {
                        await CheckBellAsync(entry, input);
                    }
                    else if (input?.Type == PacketType.REVEAL &&
                             (input.MatchId == null || input.MatchId == _match?.MatchId))
                    {
                        await RevealAsync(player);
                    }

                    continue;
                }
                bool join = entry.Action == Command.Join;

                if (join)
                {
                    _players.Add(player);
                }
                else
                {
                    if (_finishedId != null && _players.Take(Seats).Contains(player))
                    {
                        _deadline = 0;
                    }

                    if (_players.Remove(player) == false)
                    {
                        continue;
                    }
                }
                if (join == false)
                {
                    _ready.Remove(player);

                    if (_players.Count == 0)
                    {
                        _finishedId = null;

                        lock (_receipt) _pendingResult = null;
                    }
                }
                if (_finishedId != null && join && _players.Count > Seats)
                {
                    await NotifyAsync(new[]
                    {
                        player
                    }, "재경기 준비 중입니다. 빈자리를 기다립니다.");

                    continue;
                }
                if (_match != null && _hands.ContainsKey(player) && join == false)
                {
                    await LeaveMatchAsync(player);

                    continue;
                }
                if (_match == null)
                {
                    await StartIfReadyAsync();
                }
                else if (join && _hands.ContainsKey(player) == false)
                {
                    await NotifyAsync(new[]
                    {
                        player
                    }, "게임 진행 중입니다. 다음 경기까지 기다려 주세요.");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[게임] {ex.Message}");

                await NotifyAsync(_players, "경기 상태 변경 실패. 서버의 DB 설정을 확인하세요.");
            }
        }
    }

    private async Task LeaveMatchAsync(ClientSession player)
    {
        var log = _match!;

        var hand = _hands[player];

        int removed = hand.Count;

        hand.Clear();

        log.Events.Add(new LogEvent
        {
            Seq = log.Events.Count + 1, Type = "player_left", UserId = player.DbPlayerId,
            ElapsedMs = (long)(DateTime.UtcNow - log.StartedAt).TotalMilliseconds,
            CardDelta = -removed, CardCountAfter = 0
        });

        // 이미 탈락한 참가자가 창을 닫아도 순위와 턴은 다시 계산하지 않는다.
        if (removed > 0)
        {
            Eliminate(player);
        }

        _version++;

        await PublishOrFinishAsync($"{player.Nickname}님이 퇴장했습니다.");
    }

    private void ResetMatch()
    {
        _deadline = 0;

        _match = null;

        _seats = Array.Empty<ClientSession>();

        _hands.Clear();

        _places.Clear();

        _pile.Clear();

        Array.Clear(_visible);

        _turn = -1;
    }

    private record ReadyRow(string Nickname, bool Ready);

    private ReadyRow[] ReadyRows() => _players.Take(Seats)
        .Select(p => new ReadyRow(p.Nickname, _ready.Contains(p))).ToArray();

    private Task BroadcastReadyAsync()
    {
        var state = new
        {
            Type = PacketType.READY_STATE, MatchId = _finishedId, ReadyPlayers = ReadyRows(),
            AutoStartSeconds = _deadline != 0 ? ReadySeconds : 0
        };

        return Task.WhenAll(_players.Take(Seats).Select(p => p.SendAsync(state)));
    }

    private async Task StartIfReadyAsync(bool countdownExpired = false)
    {
        var seats = _players.Take(Seats).ToArray();

        if (_finishedId != null)
        {
            int ready = seats.Count(_ready.Contains);

            bool canWait = seats.Length == Seats && ready == Seats - 1 && seats.All(p => p.LoggedIn);

            if (ready < Seats && (canWait && countdownExpired) == false)
            {
                if (canWait == false)
                {
                    _deadline = 0;
                }
                else if (_deadline == 0)
                {
                    SetDeadline(seats[0], ReadySeconds);
                }

                await BroadcastReadyAsync();

                return;
            }
            _deadline = 0;
        }
        if (_players.Count < Seats)
        {
            await NotifyAsync(_players, $"게임 대기 중 ({_players.Count}/{Seats}명)");

            return;
        }
        Card[] deck;

        try
        {
            deck = await CardRepository.LoadDeckAsync();

            if (seats.Any(s => s.LoggedIn == false))
            {
                return;
            }

            Random.Shared.Shuffle(deck);

            _match = await MatchRepository.StartAsync();
        }
        catch
        {
            if (_finishedId != null)
            {
                _ready.Clear();

                await BroadcastReadyAsync();
            }
            throw;
        }
        _finishedId = null;

        lock (_receipt) _pendingResult = null;

        _ready.Clear();

        _seats = seats;

        _version = 0;

        _turn = 0;

        for (int i = 0; i < Seats; i++)
            _hands.Add(seats[i], new Queue<Card>(deck.AsSpan(i * HandSize, HandSize).ToArray()));

        Console.WriteLine($"[시작] 판 {_match.MatchId} · " +
            string.Join(", ", seats.Select(s => $"{s.Nickname} {_hands[s].Count}장")));

        SetDeadline(_seats[_turn], TurnSeconds);

        await BroadcastTableAsync(PacketType.CARDS_DEALT);
    }

    private async Task CheckBellAsync(Entry entry, Input input)
    {
        var player = entry.Player;

        if (_match == null || _hands.TryGetValue(player, out var hand) == false)
        {
            await NotifyAsync(new[]
            {
                player
            }, "참가 중인 게임이 없습니다.");

            return;
        }

        if (hand.Count == 0 || _turn < 0)
        {
            await NotifyAsync(new[]
            {
                player
            }, hand.Count == 0 ? "탈락한 플레이어는 종을 칠 수 없습니다." : "마지막 생존자가 결정되었습니다.");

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

            await NotifyAsync(new[]
            {
                player
            }, "이미 공개 상태가 바뀌어 종 입력이 무효입니다.");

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

            int seat = Array.IndexOf(_seats, player);

            int before = hand.Count;

            for (int offset = 1; offset < Seats && hand.Count > 0; offset++)
            {
                var recipient = _seats[(seat + offset) % Seats];

                var target = _hands[recipient];

                if (target.Count == 0)
                {
                    continue;
                }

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

            if (hand.Count == 0)
            {
                message += " · " + Eliminate(player);
            }

            await PublishOrFinishAsync(message);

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

    private async Task RevealAsync(ClientSession player, bool automatic = false)
    {
        if (player.LoggedIn == false)
        {
            return;
        }

        if (_match == null || _hands.TryGetValue(player, out var hand) == false)
        {
            await NotifyAsync(new[]
            {
                player
            }, "참가 중인 게임이 없습니다.");

            return;
        }
        if (hand.Count == 0 || _turn < 0)
        {
            await NotifyAsync(new[]
            {
                player
            }, hand.Count == 0 ? "탈락한 플레이어는 카드를 낼 수 없습니다." : "마지막 생존자가 결정되었습니다.");

            return;
        }
        if (_seats[_turn] != player)
        {
            await NotifyAsync(new[]
            {
                player
            }, "내 차례가 아닙니다.");

            return;
        }

        var card = hand.Dequeue();

        _pile.Add(card);

        _version++;

        _visible[_turn] = card;

        _match.Events.Add(new LogEvent
        {
            Seq = _match.Events.Count + 1, Type = "card_reveal",
            Action = automatic ? "timeout" : null,
            ElapsedMs = (long)(DateTime.UtcNow - _match.StartedAt).TotalMilliseconds,
            UserId = player.DbPlayerId, CardTypeId = card.CardTypeId,
            CardDelta = -1, CardCountAfter = hand.Count
        });

        string? message = automatic ? $"{player.Nickname} 시간 초과 · 카드 자동 공개" : null;

        if (hand.Count == 0)
        {
            message = (automatic ? message + " · " : "") + Eliminate(player);
        }
        else
        {
            AdvanceTurn();
        }

        await PublishOrFinishAsync(message);
    }

    // 빈 큐는 탈락 상태다. 탈락자의 마지막 공개 카드는 종 성공 전까지 유지한다.
    private string Eliminate(ClientSession player)
    {
        var log = _match!;

        _places.Add(player.DbPlayerId, Seats - _places.Count);

        log.Events.Add(new LogEvent
        {
            Seq = log.Events.Count + 1, Type = "player_eliminated",
            ElapsedMs = (long)(DateTime.UtcNow - log.StartedAt).TotalMilliseconds,
            UserId = player.DbPlayerId, CardCountAfter = 0
        });

        if (_hands.Values.Count(hand => hand.Count > 0) == 1)
        {
            _turn = -1;
        }
        else if (_seats[_turn] == player)
        {
            AdvanceTurn();
        }

        return $"{player.Nickname} 탈락";
    }

    private async Task PublishOrFinishAsync(string? message)
    {
        if (_turn >= 0)
        {
            await BroadcastTableAsync(PacketType.TABLE_STATE, message);

            return;
        }

        var log = _match!;

        var seats = _seats;

        var winner = seats.Single(p => _hands[p].Count > 0);

        _places.Add(winner.DbPlayerId, 1);

        log.EndedAt = DateTime.UtcNow;

        log.Players = seats.Select(p => new LogPlayer
        {
            UserId = p.DbPlayerId, Nickname = p.Nickname, Ranking = _places[p.DbPlayerId],
            FinalCardCount = _hands[p].Count
        }).OrderBy(p => p.Ranking).ToList();

        log.Events.Add(new LogEvent
        {
            Seq = log.Events.Count + 1, Type = "match_finished", UserId = winner.DbPlayerId,
            Result = "win", CardCountAfter = _hands[winner].Count,
            ElapsedMs = (long)(log.EndedAt - log.StartedAt).TotalMilliseconds
        });

        // 결과는 원래 참가자 기준으로 저장하고, 재경기에는 접속 중인 사람만 포함한다.
        ResetMatch();

        var final = new FinalResult(log, seats, winner, message);

        lock (_receipt) _pendingResult = final;

        var status = await _saves.SaveAsync(new MatchRecord(log.MatchId, log, new()
        {
            winner.DbPlayerId
        }));

        await SendResultsAsync(final, status, update: false);
    }

    private async Task SendResultsAsync(FinalResult final, SaveStatus status, bool update)
    {
        var (log, seats, winner, message) = final;

        var standings = new Dictionary<int, (int Wins, int Rank)>();

        var ranking = new List<PlayerRecord>();

        if (status.MySql)
        {
            try
            {
                ranking = await RankingRepository.TopAsync();

                for (int i = 0; i < ranking.Count; i++)
                    standings[ranking[i].Id] = (ranking[i].Wins, i + 1);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[랭킹] 결과 조회 실패: {ex.Message}");
            }
        }
        var results = log.Players.Select(p =>
        {
            bool found = standings.TryGetValue(p.UserId, out var stats);

            return new
            {
                p.Nickname, p.Ranking, p.FinalCardCount, IsWinner = p.UserId == winner.DbPlayerId,
                Wins = found ? stats.Wins : (int?)null, GlobalRank = found ? stats.Rank : (int?)null
            };
        }).ToArray();

        Console.WriteLine($"[결과] 판 {log.MatchId} · 승자 {winner.Nickname} · {status}");

        if (update == false)
        {
            lock (_receipt) _readyAfter = _order;

            _finishedId = log.MatchId;
        }
        if (status.Complete)
        {
            lock (_receipt) _pendingResult = null;
        }

        var result = new
        {
            Type = PacketType.MATCH_FINISHED, log.MatchId, LastSurvivor = winner.Nickname,
            Message = message, Saved = status.Complete, Storage = status, Results = results, ReadyPlayers = ReadyRows(),
            AutoStartSeconds = _deadline != 0 ? ReadySeconds : 0,
            TopThree = ranking.Take(3).Select((p, i) => new
            {
                Rank = i + 1, p.Nickname, p.Wins
            }).ToArray()
        };

        await Task.WhenAll(_players.Take(Seats).Select(p => seats.Contains(p)
            ? p.SendAsync(result)
            : p.SendAsync(new
            {
                Type = PacketType.READY_STATE, MatchId = log.MatchId, ReadyPlayers = result.ReadyPlayers
            })));
    }

    private void AdvanceTurn()
    {
        for (int offset = 1; offset < Seats; offset++)
        {
            int next = (_turn + offset) % Seats;

            if (_hands[_seats[next]].Count == 0)
            {
                continue;
            }

            _turn = next;

            SetDeadline(_seats[next], TurnSeconds);

            return;
        }
        _turn = -1;
    }

    private Task BroadcastTableAsync(int type, string? message = null)
    {
        var seats = _seats;

        var rows = seats.Select((s, i) => new
        {
            s.PlayerId, s.Nickname,
            Face = _visible[i] is Card c ? new string(c.Fruit[0], c.FruitCount) : "",
            Remaining = _hands[s].Count, Eliminated = _hands[s].Count == 0, Left = _players.Contains(s) == false
        }).ToArray();

        return Task.WhenAll(seats.Where(_players.Contains).Select(s => s.SendAsync(new
        {
            Type = type, _match!.MatchId, BoardVersion = _version, Message = message,
            PlayerCount = Seats, CardCount = _hands[s].Count,
            TurnPlayerId = seats[_turn].PlayerId, TurnSeconds, Players = rows
        })));
    }

    private static Task NotifyAsync(IEnumerable<ClientSession> players, string message) =>
        Task.WhenAll(players.Select(s => s.SendAsync(new NoticePacket
        {
            Type = PacketType.TABLE_NOTICE, Message = message
        })));
}
