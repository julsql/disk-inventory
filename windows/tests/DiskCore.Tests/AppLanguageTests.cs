using DiskCore;

namespace DiskCore.Tests;

public class AppLanguageTests
{
    [Fact]
    public void ChoiceIsSavedAndUnknownMeansSystem()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName(), "language.txt");
        try
        {
            Assert.Equal(AppLanguage.System, LanguageSetting.Current(path));
            LanguageSetting.Save(AppLanguage.Fr, path);
            Assert.Equal(AppLanguage.Fr, LanguageSetting.Current(path));
            File.WriteAllText(path, "klingon");
            Assert.Equal(AppLanguage.System, LanguageSetting.Current(path));
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }
}
