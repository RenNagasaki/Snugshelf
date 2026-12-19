using System.Text.Json;

namespace Snugshelf.Server.Api;

/// <summary>Ein mitgeliefertes Programm im Image (DEPLOYMENT „GPL-Pflichten“), z. B. jellyfin-ffmpeg mit seinem Quell-Tag.</summary>
public sealed record BundledProgram(string Name, string Version, string License, string SourceUrl);

/// <summary>Antwort von <c>GET /api/v1/system/licenses</c>: der Text von <c>THIRD-PARTY-NOTICES.md</c> und die Programme.</summary>
public sealed record ThirdPartyLicensesResponse(string? Notices, IReadOnlyList<BundledProgram> Programs);

public interface IThirdPartyLicenses
{
    ThirdPartyLicensesResponse Get();
}

/// <summary>
/// Liest die Dateien, die <c>tools/check-licenses.sh</c> erzeugt und das Dockerfile neben die Server-DLL legt
/// (<see cref="NoticesFile"/>, <see cref="ProgramsFile"/>). Ein Entwicklungs-Build hat sie nicht: dann
/// <c>notices = null</c> und keine Programme.
/// </summary>
public sealed class ThirdPartyLicenses(string directory) : IThirdPartyLicenses
{
    public const string NoticesFile = "THIRD-PARTY-NOTICES.md";
    public const string ProgramsFile = "third-party-programs.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Lazy<ThirdPartyLicensesResponse> _value = new(() => Load(directory));

    public ThirdPartyLicensesResponse Get() => _value.Value;

    private static ThirdPartyLicensesResponse Load(string directory)
    {
        var noticesPath = Path.Combine(directory, NoticesFile);
        var programsPath = Path.Combine(directory, ProgramsFile);
        var notices = File.Exists(noticesPath) ? File.ReadAllText(noticesPath) : null;
        var programs = File.Exists(programsPath)
            ? JsonSerializer.Deserialize<List<BundledProgram>>(File.ReadAllText(programsPath), Json) ?? []
            : [];
        return new ThirdPartyLicensesResponse(notices, programs);
    }
}
