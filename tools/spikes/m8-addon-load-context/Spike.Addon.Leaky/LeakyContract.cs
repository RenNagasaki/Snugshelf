using Snugshelf.Data;

namespace Spike.Addon.Leaky;

public static class LeakyContract
{
    public static SnugshelfDbContext Pass(SnugshelfDbContext db) => db;
}
