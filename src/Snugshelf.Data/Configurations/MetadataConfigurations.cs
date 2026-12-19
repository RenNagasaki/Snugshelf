using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Configurations;

// Metadaten-Tabellen (M1 Welle 1). Zuordnungen hängen als Bestandteile am Item (CASCADE, DATA_MODEL „FKs auf Item“),
// Stammzeilen sind über NameKey bzw. Anbieter-ID und -Schlüssel eindeutig.

internal sealed class GenreConfiguration : IEntityTypeConfiguration<Genre>
{
    public void Configure(EntityTypeBuilder<Genre> builder)
    {
        builder.ToTable("Genre");
        builder.Property(g => g.Name).HasMaxLength(Genre.MaxNameLength);
        builder.Property(g => g.NameKey).HasMaxLength(Genre.MaxNameLength);
        builder.HasIndex(g => g.NameKey).IsUnique();
    }
}

internal sealed class ItemGenreConfiguration : IEntityTypeConfiguration<ItemGenre>
{
    public void Configure(EntityTypeBuilder<ItemGenre> builder)
    {
        builder.ToTable("ItemGenre");
        builder.HasKey(x => new { x.ItemId, x.GenreId });
        builder.HasIndex(x => x.GenreId);
        builder.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Genre>().WithMany().HasForeignKey(x => x.GenreId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TagConfiguration : IEntityTypeConfiguration<Tag>
{
    public void Configure(EntityTypeBuilder<Tag> builder)
    {
        builder.ToTable("Tag");
        builder.Property(t => t.Name).HasMaxLength(Tag.MaxNameLength);
        builder.Property(t => t.NameKey).HasMaxLength(Tag.MaxNameLength);
        builder.HasIndex(t => t.NameKey).IsUnique();
    }
}

internal sealed class ItemTagConfiguration : IEntityTypeConfiguration<ItemTag>
{
    public void Configure(EntityTypeBuilder<ItemTag> builder)
    {
        builder.ToTable("ItemTag");
        builder.HasKey(x => new { x.ItemId, x.TagId });
        builder.HasIndex(x => x.TagId);
        builder.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Tag>().WithMany().HasForeignKey(x => x.TagId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PersonConfiguration : IEntityTypeConfiguration<Person>
{
    public void Configure(EntityTypeBuilder<Person> builder)
    {
        builder.ToTable("Person");
        builder.Property(p => p.Name).HasMaxLength(Person.MaxNameLength);
        builder.Property(p => p.NameKey).HasMaxLength(Person.MaxNameLength);
        builder.Property(p => p.ProfilePath).HasMaxLength(Person.MaxProfilePathLength);
        builder.Property(p => p.SearchKey).HasMaxLength(Person.MaxSearchKeyLength);
        builder.Property(p => p.ProviderId).HasMaxLength(CatalogueId.MaxProviderLength);
        builder.Property(p => p.ProviderKey).HasMaxLength(ExternalId.MaxValueLength);
        builder.Property(p => p.Biography).HasMaxLength(Person.MaxBiographyLength);
        builder.Property(p => p.BirthPlace).HasMaxLength(Person.MaxPlaceLength);
        builder.Property(p => p.KnownFor).HasMaxLength(Person.MaxDepartmentLength);
        builder.Property(p => p.DetailsLanguage).HasMaxLength(Person.MaxDepartmentLength);
        builder.Property(p => p.PhotoPath).HasMaxLength(Person.MaxPhotoPathLength);
        builder.Property(p => p.PhotoBlurHash).HasMaxLength(Person.MaxPhotoBlurHashLength);
        builder.HasIndex(p => p.NameKey);
        builder.HasIndex(p => new { p.ProviderId, p.ProviderKey }).IsUnique();
    }
}

internal sealed class CreditConfiguration : IEntityTypeConfiguration<Credit>
{
    public void Configure(EntityTypeBuilder<Credit> builder)
    {
        builder.ToTable("Credit");
        builder.Property(c => c.Kind).HasConversion<string>().HasMaxLength(16);
        builder.Property(c => c.Role).HasMaxLength(Credit.MaxRoleLength);
        builder.HasIndex(c => new { c.ItemId, c.Order });
        builder.HasIndex(c => c.PersonId);
        builder.HasOne<Item>().WithMany().HasForeignKey(c => c.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Person>().WithMany().HasForeignKey(c => c.PersonId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CollectionConfiguration : IEntityTypeConfiguration<Collection>
{
    public void Configure(EntityTypeBuilder<Collection> builder)
    {
        builder.ToTable("Collection");
        builder.Property(c => c.Name).HasMaxLength(Collection.MaxNameLength);
        builder.Property(c => c.NameKey).HasMaxLength(Collection.MaxNameLength);
        builder.Property(c => c.ProviderId).HasMaxLength(CatalogueId.MaxProviderLength);
        builder.Property(c => c.ProviderKey).HasMaxLength(ExternalId.MaxValueLength);
        // Provider is the CLR default, so EF leaves it to this DB default and always writes Manual and Smart.
        builder.Property(c => c.Kind).HasConversion<string>().HasMaxLength(16).HasDefaultValue(CollectionKind.Provider);
        builder.Property(c => c.FilterJson).HasMaxLength(Collection.MaxFilterJsonLength);
        builder.HasIndex(c => c.NameKey);
        // Provider key and name identify only provider/NFO collections (D155 (k), D166); manual and smart ones may share a name.
        builder.HasIndex(c => new { c.ProviderId, c.ProviderKey }).IsUnique().HasFilter(ProviderKindFilter);
        builder.HasIndex(c => new { c.LibraryId, c.OwnerUserId });
        builder.HasOne<User>().WithMany().HasForeignKey(c => c.OwnerUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Library>().WithMany().HasForeignKey(c => c.LibraryId).OnDelete(DeleteBehavior.Cascade);
    }

    internal const string ProviderKindFilter = "\"Kind\" = 'Provider'";
}

internal sealed class ItemCollectionConfiguration : IEntityTypeConfiguration<ItemCollection>
{
    public void Configure(EntityTypeBuilder<ItemCollection> builder)
    {
        builder.ToTable("ItemCollection");
        builder.HasKey(x => new { x.ItemId, x.CollectionId });
        builder.HasIndex(x => x.CollectionId);
        builder.HasOne<Item>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Collection>().WithMany().HasForeignKey(x => x.CollectionId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.AddedByUserId).OnDelete(DeleteBehavior.SetNull);
    }
}
