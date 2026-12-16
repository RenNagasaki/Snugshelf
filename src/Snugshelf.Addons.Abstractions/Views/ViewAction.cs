using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snugshelf.Addons.Abstractions.Views;

/// <summary>
/// The closed action set of VIEWS.md 5, written with the discriminator <c>type</c>; any other type is refused on read.
/// <c>route</c>, <c>params</c>, <c>url</c> and <c>body</c> values take bindings, which only item templates may use (the
/// host's resolver checks the position).
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(NavigateAction), "navigate")]
[JsonDerivedType(typeof(PresentAction), "present")]
[JsonDerivedType(typeof(BackAction), "back")]
[JsonDerivedType(typeof(CallAction), "call")]
[JsonDerivedType(typeof(ToggleAction), "toggle")]
[JsonDerivedType(typeof(SubmitAction), "submit")]
[JsonDerivedType(typeof(EngineAction), "engine")]
[JsonDerivedType(typeof(OpenUrlAction), "openUrl")]
[JsonDerivedType(typeof(HandoffAction), "handoff")]
[JsonDerivedType(typeof(RefreshAction), "refresh")]
public abstract record ViewAction
{
    private protected ViewAction()
    {
    }

    /// <summary>Shown by the client before the action runs.</summary>
    public ActionConfirm? Confirm { get; init; }
}

/// <summary>A confirmation dialog; every text is a server text.</summary>
public sealed record ActionConfirm
{
    public string? Title { get; init; }

    public string? Message { get; init; }

    public string? ConfirmLabel { get; init; }

    public bool? Destructive { get; init; }
}

/// <summary>Push (or with <see cref="Replace"/> replace) the view of <see cref="Route"/>.</summary>
public sealed record NavigateAction : ViewAction
{
    public required PropValue Route { get; init => field = ActionValues.Text(value, nameof(Route)); }

    public bool? Replace { get; init; }
}

/// <summary>Show the view of <see cref="Route"/> (of <c>kind: "sheet"</c>) modally.</summary>
public sealed record PresentAction : ViewAction
{
    public required PropValue Route { get; init => field = ActionValues.Text(value, nameof(Route)); }
}

/// <summary>Pop the current view or close the sheet.</summary>
public sealed record BackAction : ViewAction;

/// <summary>
/// Call one public operation: <see cref="Url"/> starts with <c>/api/v1/</c>, <see cref="Operation"/> is its
/// <c>operationId</c>.
/// </summary>
public sealed record CallAction : ViewAction
{
    public required string Operation { get; init => field = ActionValues.NonEmpty(value, nameof(Operation)); }

    public required string Method { get; init => field = ActionValues.Method(value); }

    public required PropValue Url { get; init => field = ActionValues.ApiUrl(value, nameof(Url)); }

    public ValueMap? Body { get; init; }

    public CallThen? Then { get; init; }
}

/// <summary>
/// A two-state control bound to the boolean at <see cref="Bind"/>: the client shows the new state at once, runs
/// <see cref="On"/> or <see cref="Off"/> and reverts on failure. Both are written with their <c>type</c>.
/// </summary>
public sealed record ToggleAction : ViewAction
{
    public required BindingPath Bind { get; init => field = value ?? throw new ArgumentNullException(nameof(Bind)); }

    [JsonConverter(typeof(CallActionAsViewActionConverter))]
    public required CallAction On { get; init => field = value ?? throw new ArgumentNullException(nameof(On)); }

    [JsonConverter(typeof(CallActionAsViewActionConverter))]
    public required CallAction Off { get; init => field = value ?? throw new ArgumentNullException(nameof(Off)); }
}

/// <summary>Send the enclosing form's values as the JSON body to the operation.</summary>
public sealed record SubmitAction : ViewAction
{
    public required string Operation { get; init => field = ActionValues.NonEmpty(value, nameof(Operation)); }

    public required string Method { get; init => field = ActionValues.Method(value); }

    public required PropValue Url { get; init => field = ActionValues.ApiUrl(value, nameof(Url)); }

    public CallThen? Then { get; init; }
}

/// <summary>Hand over to a native engine (VIEWS.md 6.3), for example <c>video-player</c> with <c>{ itemId, resume }</c>.</summary>
public sealed record EngineAction : ViewAction
{
    public required string Engine { get; init => field = ActionValues.NonEmpty(value, nameof(Engine)); }

    public ValueMap Params { get; init => field = value ?? throw new ArgumentNullException(nameof(Params)); } = ValueMap.Empty;
}

/// <summary>Open an external <c>https</c> link in the platform browser.</summary>
public sealed record OpenUrlAction : ViewAction
{
    public required PropValue Url { get; init => field = ActionValues.Text(value, nameof(Url)); }
}

/// <summary>Show a QR code and the short URL so the user continues on another device.</summary>
public sealed record HandoffAction : ViewAction
{
    public required PropValue Url { get; init => field = ActionValues.Text(value, nameof(Url)); }

    public required string Label { get; init => field = value ?? throw new ArgumentNullException(nameof(Label)); }
}

/// <summary>Reload the named sections, or the whole view when <see cref="Sections"/> is absent.</summary>
public sealed record RefreshAction : ViewAction
{
    public IReadOnlyList<string>? Sections { get; init; }
}

internal static class ActionValues
{
    public const string ApiPrefix = "/api/v1/";

    private static readonly string[] Methods = ["GET", "POST", "PUT", "PATCH", "DELETE"];

    public static PropValue Text(PropValue value, string name)
    {
        ArgumentNullException.ThrowIfNull(value, name);
        if (value is LiteralValue && string.IsNullOrEmpty(value.AsString()))
            throw new ArgumentException($"'{name}' is a non-empty string or a binding.", name);
        return value;
    }

    public static PropValue ApiUrl(PropValue value, string name)
    {
        Text(value, name);
        if (value.AsString() is { } url && !url.StartsWith(ApiPrefix, StringComparison.Ordinal))
            throw new ArgumentException($"'{name}' starts with '{ApiPrefix}': '{url}'.", name);
        return value;
    }

    public static string NonEmpty(string value, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
        return value;
    }

    public static string Method(string value)
    {
        ArgumentNullException.ThrowIfNull(value, nameof(CallAction.Method));
        if (!Methods.Contains(value, StringComparer.Ordinal))
            throw new ArgumentException($"'Method' is one of {string.Join(", ", Methods)}: '{value}'.", nameof(CallAction.Method));
        return value;
    }
}

internal sealed class CallActionAsViewActionConverter : JsonConverter<CallAction>
{
    public override CallAction Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        JsonSerializer.Deserialize<ViewAction>(ref reader, options) as CallAction
        ?? throw new JsonException("A toggle's 'on' and 'off' are actions of type 'call'.");

    public override void Write(Utf8JsonWriter writer, CallAction value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize<ViewAction>(writer, value, options);
}

/// <summary>What the client does after a successful <c>call</c> or <c>submit</c>, written with the discriminator <c>type</c>.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(RefreshThen), "refresh")]
[JsonDerivedType(typeof(NavigateThen), "navigate")]
[JsonDerivedType(typeof(ReplaceThen), "replace")]
[JsonDerivedType(typeof(BackThen), "back")]
[JsonDerivedType(typeof(ToastThen), "toast")]
public abstract record CallThen
{
    private protected CallThen()
    {
    }
}

/// <summary>Reload the named sections of this view.</summary>
public sealed record RefreshThen : CallThen
{
    public required IReadOnlyList<string> Sections { get; init => field = value ?? throw new ArgumentNullException(nameof(Sections)); }
}

/// <summary>Push the view of <see cref="Route"/>.</summary>
public sealed record NavigateThen : CallThen
{
    public required PropValue Route { get; init => field = ActionValues.Text(value, nameof(Route)); }
}

/// <summary>Replace the current view with the view of <see cref="Route"/>.</summary>
public sealed record ReplaceThen : CallThen
{
    public required PropValue Route { get; init => field = ActionValues.Text(value, nameof(Route)); }
}

/// <summary>Pop the current view or close the sheet.</summary>
public sealed record BackThen : CallThen;

/// <summary>Show <see cref="Text"/> (a server text) briefly.</summary>
public sealed record ToastThen : CallThen
{
    public required string Text { get; init => field = ActionValues.NonEmpty(value, nameof(Text)); }
}
