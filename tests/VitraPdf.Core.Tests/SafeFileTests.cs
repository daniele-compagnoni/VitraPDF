using VitraPdf.Core;
using Xunit;

namespace VitraPdf.Core.Tests;

public sealed class SafeFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-safe-").FullName;

    private string Target => Path.Combine(_folder, "kept.pdf");

    [Fact]
    public void Replaces_what_was_there()
    {
        File.WriteAllText(Target, "old and rather longer");
        SafeFile.Write(Target, "new"u8.ToArray());
        Assert.Equal("new", File.ReadAllText(Target));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_write_that_fails_half_way_leaves_the_old_file()
    {
        File.WriteAllText(Target, "old");
        Assert.Throws<IOException>(() => SafeFile.Write(Target, to =>
        {
            to.Write("half"u8);
            throw new IOException("The disk is full.");
        }));
        Assert.Equal("old", File.ReadAllText(Target));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void A_copy_from_a_file_that_is_gone_leaves_the_old_file()
    {
        File.WriteAllText(Target, "old");
        Assert.Throws<FileNotFoundException>(() => SafeFile.Copy(Path.Combine(_folder, "nowhere.pdf"), Target));
        Assert.Equal("old", File.ReadAllText(Target));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
