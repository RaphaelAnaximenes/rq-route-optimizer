using System.Reflection;

namespace RQ.Core;

public static class AppInfo
{
    public const string ProductName = "RQ Route Optimizer";
    public const int SchemaVersion = 1;

    // Valores padrão herdados do código v0.2. São pistas, não uma descoberta do servidor atual.
    public const string DefaultProcessName = "rqmain.exe";
    public const string DefaultTargetIp = "37.9.53.144";
    public const int DefaultTargetPort = 4254;

    public static string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "desconhecida";
}

/// <summary>Códigos de saída da CLI (documentados em docs/README.md).</summary>
public static class ExitCodes
{
    public const int Completed = 0;
    public const int InvalidInput = 2;
    public const int Cancelled = 3;
    public const int VerificationFailed = 4;
    public const int RecoveryPending = 5;
    public const int ElevationDenied = 6;
    public const int Unexpected = 7;
}
