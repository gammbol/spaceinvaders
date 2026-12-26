using System.Security.Cryptography;
using System.Text.Json;
using SpaceInvadersClient.Network;
using SpaceInvadersClient.Protocol;

namespace SpaceInvadersClient.Session;

public sealed partial class ClientSession
{
    private readonly Action<long, byte[], byte[], int>? startUdp;
    private readonly Action<long>? markUdpReady;
    private readonly Action? stopUdp;
    private DateTime bindDeadline, lastUdpSnapshot;
    private long lastUdpTick = -1;
    private string? udpId;
    private bool disableQueued;
    public UdpMode Udp { get; private set; } = UdpMode.Disabled;
    public string UdpStatus { get; private set; } = "Снимки: TCP/TLS.";
    public long UdpGeneration { get; private set; }

    private void InvalidateUdp()
    {
        ++UdpGeneration; // Любые события старого транспорта теперь неактуальны.
        stopUdp?.Invoke();
        foreach (int room in earlySnapshots.Where(s => s.Value.Udp).Select(s => s.Key).ToArray())
            earlySnapshots.Remove(room);
        udpId = null;
        ResetUdpRoomWatch();
    }
    private void ResetUdp()
    {
        InvalidateUdp();
        disableQueued = false;
        Udp = UdpMode.Disabled;
        UdpStatus = "Снимки: TCP/TLS.";
    }
    private void ResetUdpRoomWatch()
    {
        lastUdpSnapshot = Now;
        lastUdpTick = -1;
    }
    private void ObserveUdp(long tick)
    {
        if (tick <= lastUdpTick) return;
        lastUdpTick = tick;
        lastUdpSnapshot = Now;
    }
    public void RequestUdp()
    {
        if (!LoggedIn || Busy || Udp is UdpMode.Requesting or UdpMode.Binding or UdpMode.Disabling) return;
        InvalidateUdp();
        disableQueued = false;
        Udp = UdpMode.Requesting;
        UdpStatus = "Запрашиваем параметры UDP...";
        Request("udp_offer", ClientMessages.UdpOffer());
    }
    public void DisableUdp()
    {
        if (Udp == UdpMode.Disabled || Udp == UdpMode.Disabling) return;
        Fallback("UDP отключается по запросу.");
    }
    private void Fallback(string why)
    {
        InvalidateUdp();
        Udp = UdpMode.Disabling;
        disableQueued = true;
        UdpStatus = why + " Переход на TCP/TLS...";
        TryDisableRequest();
    }
    private bool TryDisableRequest()
    {
        if (!disableQueued || Busy || !LoggedIn) return false;
        disableQueued = false;
        return Request("udp_disabled", ClientMessages.UdpDisable());
    }
    private void HandleUdpOffer(JsonElement data)
    {
        if (Pending != "udp_offer") return;
        Complete("udp_offer");
        if (Udp != UdpMode.Requesting) return; // пользователь уже выключил UDP
        byte[]? key = null;
        try
        {
            string idText = data.GetProperty("id").GetString() ?? "";
            string keyText = data.GetProperty("key").GetString() ?? "";
            byte[] id = Convert.FromHexString(idText);
            key = Convert.FromHexString(keyText);
            int port = data.GetProperty("port").GetInt32();
            if (id.Length != SecretBoxPacket.IdBytes || key.Length != SecretBoxPacket.KeyBytes || port is < 1 or > 65535)
                throw new InvalidDataException("Некорректные параметры UDP.");
            if (startUdp == null) throw new InvalidOperationException("UDP-транспорт недоступен.");
            udpId = Convert.ToHexString(id);
            Udp = UdpMode.Binding;
            UdpStatus = "Зашифрованный UDP bind, ждём подтверждения...";
            bindDeadline = Now.AddSeconds(4);
            startUdp(UdpGeneration, id, key, port);
            key = null; // Транспорт принял владение ключом.
        }
        catch
        {
            Fallback("Не удалось настроить UDP.");
        }
        finally { if (key != null) CryptographicOperations.ZeroMemory(key); }
    }
    private void HandleUdpReady(JsonElement data)
    {
        string id = data.GetProperty("id").GetString() ?? "";
        if (Udp != UdpMode.Binding || !string.Equals(udpId, id, StringComparison.OrdinalIgnoreCase)) return;
        markUdpReady?.Invoke(UdpGeneration);
        Udp = UdpMode.Ready;
        UdpStatus = "Снимки: UDP + TCP/TLS.";
        ResetUdpRoomWatch();
    }
    private void PollUdp()
    {
        if (Udp == UdpMode.Binding && Now > bindDeadline)
            Fallback("UDP bind не подтверждён.");
        else if (Udp == UdpMode.Ready && InMatch && Now - lastUdpSnapshot > TimeSpan.FromSeconds(3))
            Fallback("UDP-снимки не поступают.");
    }
}
