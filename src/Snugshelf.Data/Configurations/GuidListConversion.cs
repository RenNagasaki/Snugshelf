using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Snugshelf.Data.Configurations;

internal static class GuidListConversion
{
    public static PropertyBuilder<List<Guid>> HasGuidListConversion(this PropertyBuilder<List<Guid>> property, int maxLength) =>
        property.HasMaxLength(maxLength).HasConversion(
            ids => string.Join(',', ids),
            text => text.Length == 0 ? new List<Guid>() : text.Split(',', StringSplitOptions.None).Select(Guid.Parse).ToList(),
            new ValueComparer<List<Guid>>((a, b) => a!.SequenceEqual(b!), ids => ids.Aggregate(0, (hash, id) => HashCode.Combine(hash, id)), ids => ids.ToList()));
}
