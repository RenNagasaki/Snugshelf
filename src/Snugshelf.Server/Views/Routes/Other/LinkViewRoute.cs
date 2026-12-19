using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>link</c> (VIEWS.md 8.2, D138): a <c>qrSignIn</c> form where the signed-in user enters the code a TV or console
/// shows. The form submits <c>lookupDeviceCode</c> (the device waiting for approval); "Approve sign-in" and "Deny"
/// submit the same code to <c>approveDeviceCode</c> and <c>denyDeviceCode</c>.
/// </summary>
public sealed class LinkViewRoute(IServerTexts texts) : IViewRoute
{
    public const string Route = "link";
    public const string CodeSection = "code";

    public string Pattern => Route;

    public Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var title = Text(TextKeys.OtherLinkTitle);

        var signIn = new Block
        {
            Type = "qrSignIn",
            V = 1,
            Props = ValueMap.Of(("label", Text(TextKeys.OtherLinkLookup)), ("values", new JsonObject { ["userCode"] = "" })),
            Children =
            [
                OtherBlocks.Field("textField", "userCode", Text(TextKeys.OtherLinkCode), help: Text(TextKeys.OtherLinkLead), required: true, maxLength: 16),
                ViewBlocks.Text(Text(TextKeys.OtherLinkWarning), "secondary"),
                OtherBlocks.Stack("horizontal",
                [
                    ViewBlocks.Button(Text(TextKeys.OtherLinkApprove),
                        OtherBlocks.Submit("approveDeviceCode", "POST", "auth/device-code/approve", new ToastThen { Text = Text(TextKeys.OtherLinkApproved) }),
                        style: "primary"),
                    ViewBlocks.Button(Text(TextKeys.OtherLinkDeny),
                        OtherBlocks.Submit("denyDeviceCode", "POST", "auth/device-code/deny", new ToastThen { Text = Text(TextKeys.OtherLinkDenied) }),
                        style: "destructive"),
                ]),
            ],
            Action = OtherBlocks.Submit("lookupDeviceCode", "POST", "auth/device-code/lookup"),
            A11y = new BlockA11y { Label = Text(TextKeys.OtherLinkLookup) },
        };
        return Task.FromResult<ViewDocument?>(request.Document(title, ViewKind.Form,
            [ViewBlocks.Section(CodeSection, signIn, focus: SectionFocus.Initial)]));
    }
}
