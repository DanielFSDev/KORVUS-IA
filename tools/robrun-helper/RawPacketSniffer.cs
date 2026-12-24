using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace RobRunHelper;

public sealed class RawPacketSniffer : IDisposable
{
    private readonly string? _bindInterface;
    private readonly Action<CapturedUdpPacket> _handler;
    private readonly HashSet<IPAddress> _localAddresses = new();
    private readonly List<Socket> _sockets = new();
    private readonly List<Task> _tasks = new();
    private readonly CancellationTokenSource _cancellation = new();

    public RawPacketSniffer(string? bindInterface, Action<CapturedUdpPacket> handler)
    {
        _bindInterface = bindInterface;
        _handler = handler;
    }

    public IReadOnlyCollection<IPAddress> LocalAddresses => _localAddresses;

    public void Start()
    {
        List<IPAddress> addresses = ResolveBindAddresses();
        if (addresses.Count == 0)
            throw new InvalidOperationException("Nenhum endereco IPv4 ativo encontrado. Use --interface <ip>.");

        Exception? lastError = null;
        foreach (IPAddress address in addresses)
        {
            try
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Raw, ProtocolType.IP)
                {
                    ReceiveBufferSize = 4 * 1024 * 1024
                };
                socket.Bind(new IPEndPoint(address, 0));
                socket.IOControl(IOControlCode.ReceiveAll, new byte[] { 1, 0, 0, 0 }, null);

                _localAddresses.Add(address);
                _sockets.Add(socket);
                _tasks.Add(Task.Factory.StartNew(() => ReceiveLoop(socket), TaskCreationOptions.LongRunning));
            }
            catch (Exception ex)
            {
                lastError = ex;
                Program.LogLine($"bind {address} falhou: {ex.Message}");
            }
        }

        if (_sockets.Count == 0)
            throw new InvalidOperationException($"Falha ao abrir socket bruto: {lastError?.Message}", lastError);
    }

    private List<IPAddress> ResolveBindAddresses()
    {
        if (!string.IsNullOrWhiteSpace(_bindInterface))
        {
            if (IPAddress.TryParse(_bindInterface, out IPAddress? requested))
                return new List<IPAddress> { requested };
            throw new ArgumentException($"Interface invalida: {_bindInterface}");
        }

        var addresses = new List<IPAddress>();
        foreach (NetworkInterface networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (networkInterface.OperationalStatus != OperationalStatus.Up)
                continue;
            if (networkInterface.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            foreach (UnicastIPAddressInformation unicast in networkInterface.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;
                if (addresses.Contains(unicast.Address))
                    continue;

                addresses.Add(unicast.Address);
            }
        }

        return addresses;
    }

    private void ReceiveLoop(Socket socket)
    {
        byte[] buffer = new byte[65535];

        while (!_cancellation.IsCancellationRequested)
        {
            try
            {
                int received = socket.Receive(buffer, 0, buffer.Length, SocketFlags.None);
                if (received > 0)
                    ProcessPacket(buffer.AsSpan(0, received));
            }
            catch (SocketException) when (_cancellation.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex)
            {
                Console.Error.WriteLine($"[aviso] socket bruto: {ex.Message}");
                Thread.Sleep(100);
            }
        }
    }

    private void ProcessPacket(ReadOnlySpan<byte> data)
    {
        if (data.Length < 20 || (data[0] >> 4) != 4)
            return;

        int headerLength = (data[0] & 0x0F) * 4;
        if (headerLength < 20 || data.Length < headerLength + 8 || data[9] != 17)
            return;

        int totalLength = (data[2] << 8) | data[3];
        int limit = totalLength >= headerLength + 8 && totalLength <= data.Length ? totalLength : data.Length;
        if (limit < headerLength + 8)
            return;

        IPAddress source = new(data.Slice(12, 4));
        IPAddress destination = new(data.Slice(16, 4));

        if (_localAddresses.Contains(source) || !_localAddresses.Contains(destination))
            return;

        int udpOffset = headerLength;
        int sourcePort = (data[udpOffset] << 8) | data[udpOffset + 1];
        int destinationPort = (data[udpOffset + 2] << 8) | data[udpOffset + 3];
        int udpLength = (data[udpOffset + 4] << 8) | data[udpOffset + 5];
        if (udpLength < 8)
            return;

        int payloadLength = Math.Min(udpLength - 8, limit - udpOffset - 8);
        if (payloadLength <= 0)
            return;

        byte[] payload = data.Slice(udpOffset + 8, payloadLength).ToArray();
        _handler(new CapturedUdpPacket(DateTime.UtcNow, source, sourcePort, destination, destinationPort, payload));
    }

    public void Dispose()
    {
        _cancellation.Cancel();
        foreach (Socket socket in _sockets)
        {
            try
            {
                socket.Close();
            }
            catch
            {
                // ignore cleanup errors
            }
        }

        _cancellation.Dispose();
    }
}
