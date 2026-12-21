using System;
using System.IO;
using LeitorEPUB.Helpers;

namespace LeitorEPUB.Tests;

public class BookIdentityHelperTests
{
    [Fact]
    public void IsbnVariantsProduceSameIdentity()
    {
        var a = BookIdentityHelper.CreateKeyFromIdentifier(
            null, "urn:isbn:978-85-1234-567-8");
        var b = BookIdentityHelper.CreateKeyFromIdentifier(
            "ISBN", "9788512345678");

        Assert.NotEmpty(a);
        Assert.Equal(a, b);
    }

    [Fact]
    public void UuidVariantsProduceSameIdentity()
    {
        var a = BookIdentityHelper.CreateKeyFromIdentifier(
            null, "urn:uuid:6ba7b810-9dad-11d1-80b4-00c04fd430c8");
        var b = BookIdentityHelper.CreateKeyFromIdentifier(
            "UUID", "6ba7b810-9dad-11d1-80b4-00c04fd430c8");

        Assert.NotEmpty(a);
        Assert.Equal(a, b);
    }

    [Fact]
    public void DifferentIdentifiersProduceDifferentKeys()
    {
        var a = BookIdentityHelper.CreateKeyFromIdentifier(null, "isbn:9788512345678");
        var b = BookIdentityHelper.CreateKeyFromIdentifier(null, "isbn:9788512345679");

        Assert.NotEqual(a, b);
    }

    [Fact]
    public void WeakIdentifierIsRejected()
    {
        Assert.Empty(BookIdentityHelper.CreateKeyFromIdentifier(null, "unknown"));
        Assert.Empty(BookIdentityHelper.CreateKeyFromIdentifier(null, "1"));
        Assert.Empty(BookIdentityHelper.CreateKeyFromIdentifier(null, "   "));
    }

    [Fact]
    public void FileKeyDoesNotDependOnPath()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "leitor-identity-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var original = Path.Combine(directory, "livro.epub");
            var copy = Path.Combine(directory, "copia-do-livro.epub");
            File.WriteAllText(original, "conteúdo do livro");
            File.Copy(original, copy);

            var a = BookIdentityHelper.CreateKeyFromFile(original);
            var b = BookIdentityHelper.CreateKeyFromFile(copy);

            Assert.NotEmpty(a);
            Assert.Equal(a, b);
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch { }
        }
    }
}
