namespace SpaceInvadersClient.Session;

public enum Screen { Connection, Connecting, Lobby, Waiting, Match, Spectator, Result }
public enum UdpMode { Disabled, Requesting, Binding, Ready, Disabling }
public record RoomEntry(int Id, string Host);
public record MatchEntry(int Id, string[] Names, bool Bot, int Spectators);
public record ScoreEntry(string Name, int Wins);
public record ChatEntry(string From, string Message);
public record MatchResult(int RoomId, int Winner, string Reason, bool ScoreSaved, bool WasSpectator);
