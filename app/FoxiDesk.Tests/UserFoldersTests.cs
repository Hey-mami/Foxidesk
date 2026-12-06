using FoxiDesk.Core.Diagnostics;
using Xunit;

namespace FoxiDesk.Tests;

public class UserFoldersTests
{
    [Fact]
    public void Returns_fully_qualified_paths_or_throws()
    {
        foreach (var f in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
        {
            string p;
            try
            {
                p = UserFolders.Get(f);
            }
            catch (InvalidOperationException)
            {
                continue; // ortamda hiçbiri yok: göreli yol yerine istisna (doğru davranış)
            }
            Assert.True(Path.IsPathFullyQualified(p), p);
        }
    }
}
