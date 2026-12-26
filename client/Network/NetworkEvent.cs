using System.Text.Json;

namespace SpaceInvadersClient.Network;

public record NetworkEvent(string Type, JsonElement Data, string Message = "");
