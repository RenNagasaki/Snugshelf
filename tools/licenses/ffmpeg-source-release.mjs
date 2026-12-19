// Release des Quellarchivs von jellyfin-ffmpeg am GitHub-Mirror (GPLv3 §6, DEPLOYMENT „Quelle von jellyfin-ffmpeg“).
// Reine Logik für tools/publish-ffmpeg-source-github.mjs (CI-Job `ffmpeg:source:github`), getestet daneben.
// Das Archiv wird nie neu erzeugt, sondern aus dem Generic Package kopiert: pinned=no-Einträge sähen sonst anders aus.

/** Tag und Name des Releases je ffmpeg-Version (eins je Version, nicht je Snugshelf-Release). */
export function releaseTag(version) {
  return `jellyfin-ffmpeg-${version}`;
}

/** Dateien des Generic Packages `jellyfin-ffmpeg-source/<version>` (Namen aus tools/fetch-jellyfin-ffmpeg-source.mjs). */
export function packageFiles(version) {
  const archive = `jellyfin-ffmpeg-${version}-source.tar.xz`;
  return { archive, checksum: `${archive}.sha256` };
}

/** Liest `<hex>  <datei>` und prüft, dass die Zeile zum Archiv gehört. */
export function parseChecksum(text, archiveName) {
  const match = /^([0-9a-f]{64}) [ *]?(\S+)\s*$/.exec(text.trim());
  if (!match) throw new Error('checksum file is not "<sha256>  <file>"');
  if (match[2] !== archiveName) throw new Error(`checksum file names ${match[2]}, expected ${archiveName}`);
  return match[1];
}

/**
 * Was mit einer Datei geschieht. Vorhanden mit gleicher Größe (und gleichem Digest, wo GitHub einen meldet) →
 * überspringen. Vorhanden und abweichend oder halb hochgeladen → Fehler: Assets und Releases werden nie gelöscht
 * oder ersetzt, solange Images mit dieser Version ausgeliefert sind, das klärt ein Mensch.
 * @param {{name: string, size: number, state?: string, digest?: string|null}|undefined} existing
 * @param {{name: string, size: number, sha256: string}} local
 * @returns {'upload'|'skip'}
 */
export function assetAction(existing, local) {
  if (!existing) return 'upload';
  if (existing.state && existing.state !== 'uploaded') {
    throw new Error(`asset ${local.name} exists in state "${existing.state}" (failed upload), resolve it by hand`);
  }
  const sameDigest = !existing.digest || existing.digest === `sha256:${local.sha256}`;
  if (existing.size === local.size && sameDigest) return 'skip';
  throw new Error(`asset ${local.name} differs from the package (size ${existing.size} vs ${local.size}, digest ${existing.digest ?? '-'}); nothing replaced`);
}

/** Text des Releases: Inhalt, MANIFEST.tsv, Prüfsumme und die Lücke pinned=no. */
export function releaseBody(version, sha256, upstreamTagUrl) {
  const { archive } = packageFiles(version);
  return `Corresponding Source (GPLv3 §6) of the jellyfin-ffmpeg package \`jellyfin-ffmpeg8 ${version}\` bundled in the Snugshelf container images.

**Contents of \`${archive}\`:** the upstream tag (${upstreamTagUrl}) plus every source that its \`docker-build.sh\` downloads while building the package (libva, Mesa, Intel media-driver and MediaSDK, libplacebo, dav1d, fdk-aac-stripped, rkmpp/rkrga and others, with their patches). These end up in \`/usr/lib/jellyfin-ffmpeg/lib\` inside the image.

**\`MANIFEST.tsv\`** (inside the archive) lists every entry with kind, name, URL, ref, the resolved commit or sha256, whether it is pinned, and where it was fetched from. \`README.md\` next to it describes the layout.

**sha256** of the archive: \`${sha256}\` (also in \`${archive}.sha256\`).

**Known gap (\`pinned=no\` in the manifest):** upstream clones \`intel-vaapi-driver\` without a ref and rkmpp/rkrga from branches. The archive records the state at the time it was assembled; the binaries in the package may have been built from a slightly different state.

This release stays available as long as images with this jellyfin-ffmpeg version are distributed. Ubuntu packages in the image have their sources at Ubuntu.`;
}
