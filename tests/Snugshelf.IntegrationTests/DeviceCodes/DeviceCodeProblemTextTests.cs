using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.DeviceCodes;
using Snugshelf.Server.Http;
using static Snugshelf.IntegrationTests.DeviceCodes.DeviceCodeRig;

namespace Snugshelf.IntegrationTests.DeviceCodes;

/// <summary>
/// Server-localized problems of the device code routes (D173, VIEWS.md 4.5 and 9.3): the <c>link</c> form targets
/// <c>lookupDeviceCode</c>, <c>approveDeviceCode</c> and <c>denyDeviceCode</c> answer a wrong code with <c>errors.userCode</c>
/// in the user's language, never echoing the code; a start names what the device sent wrong and how long to wait. Both providers.
/// </summary>
public sealed class DeviceCodeProblemTextTests(PostgresFixture postgres)
{
    private const string WrongCode = "ZZZZ-ZZZZ";
    private const string German = "Dieser Code ist unbekannt, abgelaufen oder schon verwendet. Prüf den Code, den das Gerät zeigt.";
    private const string English = "This code is unknown, expired or already used. Check the code the device shows.";

    /// <summary>A wrong code to <paramref name="action"/>: German by the user's locale over the header, English by the header without a locale.</summary>
    private async Task A_wrong_code_answers_the_user_code_field(DatabaseKind kind, string action)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres);
        await rig.Host.SetLocaleAsync(rig.Alice.Id, "de");
        var path = "/api/v1/auth/device-code/" + action;

        var german = await rig.Host.SendAsync(HttpMethod.Post, path, "en", rig.AliceTokens.AccessToken, new { userCode = WrongCode }, Browser);
        var english = await rig.Host.SendAsync(HttpMethod.Post, path, "en", rig.BobTokens.AccessToken, new { userCode = WrongCode }, Tv);

        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.CodeInvalid, German, German),
            (german.Status, german.Code, german.Detail, german.Error(DeviceCodeService.UserCodeField)));
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.CodeInvalid, English, English),
            (english.Status, english.Code, english.Detail, english.Error("userCode")));
        Assert.Equal(["userCode"], german.Body.GetProperty("errors").EnumerateObject().Select(p => p.Name));
        Assert.DoesNotContain(WrongCode, german.Body.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public Task LookupDeviceCode_answers_a_wrong_code_at_the_user_code_field(DatabaseKind kind) =>
        A_wrong_code_answers_the_user_code_field(kind, "lookup");

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public Task ApproveDeviceCode_answers_a_wrong_code_at_the_user_code_field(DatabaseKind kind) =>
        A_wrong_code_answers_the_user_code_field(kind, "approve");

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public Task DenyDeviceCode_answers_a_wrong_code_at_the_user_code_field(DatabaseKind kind) =>
        A_wrong_code_answers_the_user_code_field(kind, "deny");

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_start_names_the_missing_name_and_the_wait_for_open_codes_in_the_header_language(DatabaseKind kind)
    {
        await using var rig = await DeviceCodeRig.StartAsync(kind, postgres, s => s.AddSingleton(new DeviceCodeLimits { MaxOpenTotal = 1 }));
        const string Path = "/api/v1/auth/device-code";
        var nameless = new { platform = "android-tv" };

        var germanName = await rig.Host.SendAsync(HttpMethod.Post, Path, "de", body: nameless, from: Tv);
        var englishName = await rig.Host.SendAsync(HttpMethod.Post, Path, "en", body: nameless, from: Tv);
        await rig.StartCodeAsync(IPAddress.Parse("203.0.113.20"));
        var germanFull = await rig.Host.SendAsync(HttpMethod.Post, Path, "de", body: new { deviceName = "TV", platform = "android-tv" }, from: Tv);
        var englishFull = await rig.Host.SendAsync(HttpMethod.Post, Path, "en", body: new { deviceName = "TV", platform = "android-tv" }, from: Tv);

        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.BadRequest, "Das Gerät hat seinen Namen nicht mitgeschickt. Aktualisiere die App."),
            (germanName.Status, germanName.Code, germanName.Detail));
        Assert.Equal((HttpStatusCode.BadRequest, ProblemCodes.BadRequest, "The device did not send its name. Update the app."),
            (englishName.Status, englishName.Code, englishName.Detail));
        Assert.Equal((HttpStatusCode.TooManyRequests, "600", "Zu viele Anmeldungen warten auf Bestätigung. Versuch es in 600 Sekunden noch einmal."),
            (germanFull.Status, germanFull.RetryAfter, germanFull.Detail));
        Assert.Equal((HttpStatusCode.TooManyRequests, "600", "Too many sign-ins are waiting for approval. Try again in 600 seconds."),
            (englishFull.Status, englishFull.RetryAfter, englishFull.Detail));
    }
}
