using System.Reflection;

namespace PrismWave_WinUI.Models;

public static class ApplicationVersion
{
    public static string Current { get; } = typeof(ApplicationVersion).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(ApplicationVersion).Assembly.GetName().Version?.ToString(3) ?? "2.0.0";
}
