using System;

using System.Collections.Generic;

using MongoDB.Bson;

using MongoDB.Bson.Serialization.Attributes;

namespace HalliGalliServer;

public sealed class MatchLog
{
    [BsonId] public ObjectId Id
    {
        get;

        set;
    }
    [BsonElement("match_id")] public long MatchId
    {
        get;

        set;
    }
    [BsonElement("started_at")] public DateTime StartedAt
    {
        get;

        set;
    }
    [BsonElement("ended_at")] public DateTime EndedAt
    {
        get;

        set;
    }
    [BsonElement("players")] public List<LogPlayer> Players
    {
        get;

        set;
    } = new();
    [BsonElement("events")] public List<LogEvent> Events
    {
        get;

        set;
    } = new();
}

public sealed class LogPlayer
{
    [BsonElement("user_id")] public int UserId
    {
        get;

        set;
    }
    [BsonElement("nickname")] public string Nickname
    {
        get;

        set;
    } = "";
    [BsonElement("final_card_count")] public int FinalCardCount
    {
        get;

        set;
    }
    [BsonElement("ranking")] public int? Ranking
    {
        get;

        set;
    }
}

public sealed class LogEvent
{
    [BsonElement("seq")] public int Seq
    {
        get;

        set;
    }
    [BsonElement("elapsed_ms")] public long ElapsedMs
    {
        get;

        set;
    }
    [BsonElement("type")] public string Type
    {
        get;

        set;
    } = "";
    [BsonElement("user_id")] public int UserId
    {
        get;

        set;
    }
    [BsonElement("card_type_id"), BsonIgnoreIfNull] public int? CardTypeId
    {
        get;

        set;
    }
    [BsonElement("action"), BsonIgnoreIfNull] public string? Action
    {
        get;

        set;
    }
    [BsonElement("result"), BsonIgnoreIfNull] public string? Result
    {
        get;

        set;
    }
    [BsonElement("client_timestamp_ms"), BsonIgnoreIfNull] public long? ClientTimestamp
    {
        get;

        set;
    }
    [BsonElement("server_received_at"), BsonIgnoreIfNull] public DateTime? ReceivedAt
    {
        get;

        set;
    }
    [BsonElement("server_ticks"), BsonIgnoreIfNull] public long? ServerTicks
    {
        get;

        set;
    }
    [BsonElement("input_order"), BsonIgnoreIfNull] public long? InputOrder
    {
        get;

        set;
    }
    [BsonElement("board_version"), BsonIgnoreIfNull] public long? BoardVersion
    {
        get;

        set;
    }
    [BsonElement("card_delta"), BsonIgnoreIfNull] public int? CardDelta
    {
        get;

        set;
    }
    [BsonElement("card_count_after"), BsonIgnoreIfNull] public int? CardCountAfter
    {
        get;

        set;
    }
}
