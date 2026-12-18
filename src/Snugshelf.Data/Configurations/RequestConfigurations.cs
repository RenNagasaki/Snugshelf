using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

internal sealed class MediaRequestConfiguration : IEntityTypeConfiguration<MediaRequest>
{
    private static readonly ValueComparer<List<int>?> IntListComparer = new(
        (a, b) => a == null ? b == null : b != null && a.SequenceEqual(b),
        list => list == null ? 0 : list.Aggregate(0, (hash, value) => HashCode.Combine(hash, value)),
        list => list == null ? null : list.ToList());

    private static readonly ValueComparer<Dictionary<int, List<int>>?> EpisodeMapComparer = new(
        (a, b) => Serialize(a) == Serialize(b),
        map => Serialize(map).GetHashCode(StringComparison.Ordinal),
        map => map == null ? null : map.ToDictionary(e => e.Key, e => e.Value.ToList()));

    private static readonly ValueComparer<Dictionary<string, string>?> IdMapComparer = new(
        (a, b) => SerializeIds(a) == SerializeIds(b),
        map => SerializeIds(map).GetHashCode(StringComparison.Ordinal),
        map => map == null ? null : new Dictionary<string, string>(map, StringComparer.Ordinal));

    public void Configure(EntityTypeBuilder<MediaRequest> builder)
    {
        builder.ToTable("MediaRequest");
        builder.Property(r => r.Kind).HasConversion<string>().HasMaxLength(10);
        builder.Property(r => r.CatalogueProvider).HasMaxLength(CatalogueId.MaxProviderLength);
        builder.Property(r => r.CatalogueKey).HasMaxLength(ExternalId.MaxValueLength);
        builder.Property(r => r.AlternateIds).HasMaxLength(4000).HasConversion(IdMapToJson(), IdMapComparer);
        builder.Property(r => r.Title).HasMaxLength(MediaRequest.MaxTitleLength);
        builder.Property(r => r.PosterPath).HasMaxLength(Person.MaxProfilePathLength);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(r => r.Seasons).HasMaxLength(4000).HasConversion(IntListToJson(), IntListComparer);
        builder.Property(r => r.Tags).HasMaxLength(4000).HasConversion(IntListToJson(), IntListComparer);
        builder.Property(r => r.AiredEpisodes).HasMaxLength(20000).HasConversion(EpisodeMapToJson(), EpisodeMapComparer);
        builder.Property(r => r.RootFolderPath).HasMaxLength(ArrRequestTarget.MaxRootFolderLength);
        builder.Property(r => r.FailureCode).HasMaxLength(MediaRequest.MaxFailureCodeLength);
        builder.Property(r => r.DeclineReason).HasMaxLength(MediaRequest.MaxDeclineReasonLength);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(r => r.DecidedByUserId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<ArrRequestTarget>().WithMany().HasForeignKey(r => r.TargetId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<ArrInstance>().WithMany().HasForeignKey(r => r.ArrInstanceId).OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(r => new { r.UserId, r.CreatedAt });
        builder.HasIndex(r => r.Status);
        builder.HasIndex(r => new { r.Kind, r.CatalogueProvider, r.CatalogueKey });
    }

    internal static ValueComparer<List<int>?> IntLists => IntListComparer;

    internal static ValueConverter<List<int>?, string> IntListConverter() => IntListToJson();

    // EF never passes null to a converter, so null columns stay null without a null-aware converter.
    private static ValueConverter<List<int>?, string> IntListToJson() => new(
        list => JsonSerializer.Serialize(list!, (JsonSerializerOptions?)null),
        json => JsonSerializer.Deserialize<List<int>>(json, (JsonSerializerOptions?)null) ?? new List<int>());

    private static ValueConverter<Dictionary<int, List<int>>?, string> EpisodeMapToJson() => new(
        map => Serialize(map),
        json => JsonSerializer.Deserialize<Dictionary<int, List<int>>>(json, (JsonSerializerOptions?)null) ?? new Dictionary<int, List<int>>());

    private static ValueConverter<Dictionary<string, string>?, string> IdMapToJson() => new(
        map => SerializeIds(map),
        json => JsonSerializer.Deserialize<Dictionary<string, string>>(json, (JsonSerializerOptions?)null) ?? new Dictionary<string, string>());

    private static string SerializeIds(Dictionary<string, string>? map) =>
        map == null ? string.Empty : JsonSerializer.Serialize(new SortedDictionary<string, string>(map, StringComparer.Ordinal), (JsonSerializerOptions?)null);

    private static string Serialize(Dictionary<int, List<int>>? map) =>
        map == null ? string.Empty : JsonSerializer.Serialize(new SortedDictionary<int, List<int>>(map), (JsonSerializerOptions?)null);
}

internal sealed class ArrLibraryEntryConfiguration : IEntityTypeConfiguration<ArrLibraryEntry>
{
    public void Configure(EntityTypeBuilder<ArrLibraryEntry> builder)
    {
        builder.ToTable("ArrLibraryEntry");
        builder.Property(e => e.Kind).HasConversion<string>().HasMaxLength(10);
        builder.Property(e => e.TmdbId).HasMaxLength(ExternalId.MaxValueLength);
        builder.Property(e => e.TvdbId).HasMaxLength(ExternalId.MaxValueLength);
        builder.Property(e => e.HeldSeasons).HasMaxLength(4000)
            .HasConversion(MediaRequestConfiguration.IntListConverter(), MediaRequestConfiguration.IntLists);
        builder.HasOne<ArrInstance>().WithMany().HasForeignKey(e => e.ArrInstanceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(e => new { e.ArrInstanceId, e.EntryId }).IsUnique();
        builder.HasIndex(e => new { e.Kind, e.TmdbId });
        builder.HasIndex(e => new { e.Kind, e.TvdbId });
    }
}
