using Renci.SshNet;

namespace SkyrimTogetherLauncher.Services;

public sealed class VpsRelayChecker
{
    public async Task<string> CheckAsync(string host, int port, string username, string password, CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            using var client = new SshClient(host, username, password);
            client.Connect();
            try
            {
                var dnatOk = RunCheck(client, $"iptables -t nat -L PREROUTING -n | grep -q 'dpt:{port}' && echo OK || echo MISSING");
                var forwardOk = RunCheck(client, $"iptables -L FORWARD -n | grep -q 'dpt:{port}' && echo OK || echo MISSING");

                return
                    $"DNAT (перенаправление порта {port}): {(dnatOk ? "OK" : "ОТСУТСТВУЕТ")}{Environment.NewLine}" +
                    $"FORWARD (разрешение пропуска): {(forwardOk ? "OK" : "ОТСУТСТВУЕТ")}";
            }
            finally
            {
                client.Disconnect();
            }
        }, cancellationToken);
    }

    private static bool RunCheck(SshClient client, string command)
    {
        using var cmd = client.CreateCommand(command);
        var result = cmd.Execute();
        return result.Trim() == "OK";
    }
}
