namespace HalliGalliServer
{
    /// <summary>TCP 패킷 종류</summary>
    public static class PacketType
    {
        // 클라이언트 → 서버
        public const int LOGIN = 1;

        public const int REVEAL = 3;

        public const int BELL = 4;

        public const int READY = 5;

        public const int PING = 6;

        // 서버 → 클라이언트
        public const int WELCOME    = 11;

        public const int LOGIN_FAILED = 13;

        public const int PONG = 14;

        public const int TABLE_NOTICE = 50;

        public const int CARDS_DEALT = 51;

        public const int TABLE_STATE = 52;

        public const int MATCH_FINISHED = 53;

        public const int READY_STATE = 54;
    }

    public class LoginPacket
    {
        public int    Type
        {
            get;

            set;
        } = PacketType.LOGIN;

        public string Nickname
        {
            get;

            set;
        } = "";
    }

    public class WelcomePacket
    {
        public int    Type
        {
            get;

            set;
        } = PacketType.WELCOME;

        public int    PlayerId
        {
            get;

            set;
        }
        public string Message
        {
            get;

            set;
        } = "";

        /// <summary>서버가 확정한 닉네임 (DB 에 있는 이름)</summary>
        public string Nickname
        {
            get;

            set;
        } = "";

        public int UserId
        {
            get;

            set;
        }
        public int Wins
        {
            get;

            set;
        }
    }

    public class NoticePacket
    {
        public int    Type
        {
            get;

            set;
        }
        public string Message
        {
            get;

            set;
        } = "";
    }
}
