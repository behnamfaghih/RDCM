using System.IO;
using RDCM;

/// <summary>
/// A10 on the hosted lab (.github/workflows/rdcm-mstsc-files.yml): writes the lab's connections as .rdp files with RDCM's
/// own export, so .github/scripts/Test-RdcmMstscFiles.ps1 can open each one in Remote Desktop Connection (mstsc) itself.
/// The files hold the lab host, its throwaway user and the lab gateway from RDCM_LAB_HOST, RDCM_LAB_USER and
/// RDCM_GATEWAY_HOST; never a password. Refused outside a GitHub-hosted runner. Opt-in, never part of the ordinary suite.
/// </summary>
internal static class MstscFileLab
{
    public static int Write(string folder)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Console.WriteLine("FAIL mstsc files: refused outside a GitHub-hosted runner.");
            return 2;
        }
        var host = Environment.GetEnvironmentVariable("RDCM_LAB_HOST")?.Trim();
        var user = Environment.GetEnvironmentVariable("RDCM_LAB_USER")?.Trim() ?? "";
        var gateway = Environment.GetEnvironmentVariable("RDCM_GATEWAY_HOST")?.Trim();
        if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(gateway))
        {
            Console.WriteLine("FAIL mstsc files: RDCM_LAB_HOST and RDCM_GATEWAY_HOST must be set (run the lab set-up scripts first).");
            return 2;
        }
        Directory.CreateDirectory(folder);
        ConnectionProfile Lab(string name, ProfileGateway? route = null, bool admin = false, int? attempts = null) => new()
        {
            Name = name, Host = host, Username = user, Group = "mstsc lab", Gateway = route, AdminSession = admin,
            ReconnectAttempts = attempts
        };
        var profiles = new[]
        {
            Lab("direct"),
            Lab("gateway", new ProfileGateway { Host = gateway }),
            Lab("gateway-bypass-shared", new ProfileGateway { Host = gateway, BypassForLocalAddresses = true, UseGatewaySignInForComputer = true }),
            Lab("admin", admin: true),
            Lab("reconnect", attempts: 7),
            Lab("reconnect-never", attempts: 0)
        };
        var results = RdpFileExport.Export(folder, profiles);
        foreach (var result in results)
            Console.WriteLine(result.Path is { } path ? $"WROTE {Path.GetFileName(path)}" : $"FAIL {result.Profile.Name}: {result.Error}");
        return results.All(result => result.Path is not null) ? 0 : 1;
    }
}
