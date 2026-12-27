using Snugshelf.Core.Problems;

namespace Snugshelf.Server.Addons.Install;

/// <summary>
/// Problem codes of addon installation, updates, removal, data deletion, repositories and publisher keys (ADDONS.md 7,
/// plan <c>m8-addon-install</c>). A reason is a site text key (D173), built by <see cref="PackageInvalidText"/>,
/// <see cref="IncompatibleText"/> and <see cref="DataInUseText"/>.
/// </summary>
public static class AddonInstallErrors
{
    /// <summary>413: the package file is larger than <c>Addons:MaxPackageMiB</c>.</summary>
    public const string PackageTooLarge = "addon.package_too_large";

    /// <summary>400: the package breaks a path, size or manifest rule; the reason is a site key (<see cref="PackageInvalidReasons"/>).</summary>
    public const string PackageInvalid = "addon.package_invalid";

    /// <summary>400: the manifest does not fit this server; the reason is a site key (<see cref="IncompatibleReasons"/>).</summary>
    public const string Incompatible = "addon.incompatible";

    /// <summary>400: the SHA-256 of the package differs from the expected hash.</summary>
    public const string HashMismatch = "addon.hash_mismatch";

    /// <summary>400: <c>signature.json</c> is malformed or fails with a trusted key; never confirmable.</summary>
    public const string SignatureInvalid = "addon.signature_invalid";

    /// <summary>400: the package is unsigned (or signed by an unknown key) and the commit did not confirm it.</summary>
    public const string UnsignedNeedsConfirmation = "addon.unsigned_needs_confirmation";

    /// <summary>400: the manifest id is reserved for first-party addons (<c>snugshelf.*</c>).</summary>
    public const string IdReserved = "addon.id_reserved";

    /// <summary>409: the version is not newer than the installed (or pending) version.</summary>
    public const string VersionNotNewer = "addon.version_not_newer";

    /// <summary>409: the addon is waiting for its removal at the next start.</summary>
    public const string RemovePending = "addon.remove_pending";

    /// <summary>409: another install, update, confirmation, removal or data deletion of this addon is running.</summary>
    public const string Busy = "addon.busy";

    /// <summary>404: the inspection token is unknown, malformed or expired.</summary>
    public const string InspectionNotFound = "addon.inspection_not_found";

    /// <summary>502: the package or index could not be downloaded.</summary>
    public const string DownloadFailed = "addon.download_failed";

    /// <summary>400: the URL is not https or points to an address the download rules refuse.</summary>
    public const string UrlNotAllowed = "addon.url_not_allowed";

    /// <summary>409: data deletion needs an addon whose status is <c>missing</c> and whose folder is gone.</summary>
    public const string NotRemoved = "addon.not_removed";

    /// <summary>409: libraries or import sources of the addon still exist.</summary>
    public const string DataInUse = "addon.data_in_use";

    /// <summary>Job error of <c>addon-delete-data</c>: a deletion run holds the addon's services (retryable).</summary>
    public const string DeletionRunning = "addon.deletion_running";

    /// <summary>Job error of a queued job of a deleted addon, which ends <c>Interrupted</c> (requests carry <c>addon.data_deleted</c>).</summary>
    public const string JobDataDeleted = "addon.job_data_deleted";

    /// <summary>409: no update was found for the addon.</summary>
    public const string NoUpdate = "addon.no_update";

    /// <summary>409: neither the addon nor its pending version waits for a confirmation.</summary>
    public const string NotAwaitingConfirmation = "addon.not_awaiting_confirmation";

    /// <summary>409: the addon is not waiting for its removal, so there is nothing to undo.</summary>
    public const string NotRemovePending = "addon.not_remove_pending";

    /// <summary>400: the repository URL or its index is invalid.</summary>
    public const string RepositoryInvalid = "addon.repository_invalid";

    /// <summary>409: a repository with this URL exists already.</summary>
    public const string RepositoryExists = "addon.repository_exists";

    /// <summary>404: the repository id is unknown.</summary>
    public const string RepositoryNotFound = "addon.repository_not_found";

    /// <summary>400: the public key is not a base64 Ed25519 SubjectPublicKeyInfo.</summary>
    public const string KeyInvalid = "addon.key_invalid";

    /// <summary>409: the key is trusted already.</summary>
    public const string KeyExists = "addon.key_exists";

    /// <summary>404: no trusted key has this fingerprint.</summary>
    public const string KeyNotFound = "addon.key_not_found";

    /// <summary>
    /// 409: a first-party addon (<c>snugshelf.*</c>) can only be enabled and disabled: remove, undo removal and confirm
    /// refuse it, and delete data unless the image no longer ships it (status <c>missing</c>, no bundled file names it).
    /// </summary>
    public const string FirstParty = "addon.first_party";

    /// <summary>Every code of this class, for the web contract.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        PackageTooLarge, PackageInvalid, Incompatible, HashMismatch, SignatureInvalid, UnsignedNeedsConfirmation, IdReserved,
        VersionNotNewer, RemovePending, Busy, InspectionNotFound, DownloadFailed, UrlNotAllowed, NotRemoved, DataInUse, DeletionRunning, JobDataDeleted, NoUpdate,
        NotAwaitingConfirmation, NotRemovePending, RepositoryInvalid, RepositoryExists, RepositoryNotFound, KeyInvalid, KeyExists,
        KeyNotFound, FirstParty,
    ];

    /// <summary>Reason keys of <see cref="PackageInvalid"/>.</summary>
    public static class PackageInvalidReasons
    {
        /// <summary>An absolute path, a <c>..</c> segment, a backslash or a drive letter.</summary>
        public const string Path = "path";

        /// <summary>A link entry (zip external attributes).</summary>
        public const string Link = "link";

        /// <summary>Two entries with the same name, ignoring case.</summary>
        public const string Duplicate = "duplicate";

        /// <summary>More than 10000 entries.</summary>
        public const string Entries = "entries";

        /// <summary>The extracted content is larger than 4 x <c>Addons:MaxPackageMiB</c>.</summary>
        public const string ExtractedSize = "extracted_size";

        /// <summary>No <c>addon.json</c> at the package root.</summary>
        public const string ManifestMissing = "manifest_missing";

        /// <summary><c>addon.json</c> breaks a manifest rule (ADDONS.md 4.1).</summary>
        public const string Manifest = "manifest";

        /// <summary>The manifest's <c>contributes</c> is longer than 16000 characters.</summary>
        public const string ContributesSize = "contributes_size";

        /// <summary>The file is not a zip archive, or the archive is damaged.</summary>
        public const string Archive = "archive";

        /// <summary>The manifest's id or version differs from the repository entry the package was fetched for.</summary>
        public const string RepositoryEntry = "repository_entry";

        public static IReadOnlyList<string> All { get; } =
            [Path, Link, Duplicate, Entries, ExtractedSize, ManifestMissing, Manifest, ContributesSize, Archive, RepositoryEntry];
    }

    /// <summary>Reason keys of <see cref="Incompatible"/>.</summary>
    public static class IncompatibleReasons
    {
        /// <summary>The manifest's contract range does not include this server's contract version.</summary>
        public const string Contract = "contract";

        /// <summary>The manifest's <c>minServerVersion</c> is newer than this server.</summary>
        public const string ServerVersion = "server_version";

        /// <summary>The manifest's license is not allowed (ADDONS.md 8).</summary>
        public const string License = "license";

        public static IReadOnlyList<string> All { get; } = [Contract, ServerVersion, License];
    }

    /// <summary>The site text of <see cref="PackageInvalid"/> for one of <see cref="PackageInvalidReasons"/>.</summary>
    public static ProblemText PackageInvalidText(string reason) => ProblemText.Of(reason switch
    {
        PackageInvalidReasons.Path => "problems.addon.package_invalid.path",
        PackageInvalidReasons.Link => "problems.addon.package_invalid.link",
        PackageInvalidReasons.Duplicate => "problems.addon.package_invalid.duplicate",
        PackageInvalidReasons.Entries => "problems.addon.package_invalid.entries",
        PackageInvalidReasons.ExtractedSize => "problems.addon.package_invalid.extracted_size",
        PackageInvalidReasons.ManifestMissing => "problems.addon.package_invalid.manifest_missing",
        PackageInvalidReasons.Manifest => "problems.addon.package_invalid.manifest",
        PackageInvalidReasons.ContributesSize => "problems.addon.package_invalid.contributes_size",
        PackageInvalidReasons.Archive => "problems.addon.package_invalid.archive",
        PackageInvalidReasons.RepositoryEntry => "problems.addon.package_invalid.repository_entry",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Not a reason of addon.package_invalid."),
    });

    /// <summary>The site text of <see cref="Incompatible"/> for one of <see cref="IncompatibleReasons"/>.</summary>
    public static ProblemText IncompatibleText(string reason) => ProblemText.Of(reason switch
    {
        IncompatibleReasons.Contract => "problems.addon.incompatible.contract",
        IncompatibleReasons.ServerVersion => "problems.addon.incompatible.server_version",
        IncompatibleReasons.License => "problems.addon.incompatible.license",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Not a reason of addon.incompatible."),
    });

    /// <summary>
    /// The text of <see cref="DataInUse"/> while libraries or non-archived import sources of the addon exist;
    /// <paramref name="types"/> are the library type names the libraries have. A site key, so the default text needs no
    /// arguments.
    /// </summary>
    public static ProblemText DataInUseText(int libraries, int importSources, IReadOnlyCollection<string> types)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(libraries);
        ArgumentOutOfRangeException.ThrowIfNegative(importSources);
        ArgumentNullException.ThrowIfNull(types);
        return ProblemText.Of("problems.addon.data_in_use.counts",
            ("libraries", libraries), ("sources", importSources), ("types", string.Join(", ", types)));
    }

}
