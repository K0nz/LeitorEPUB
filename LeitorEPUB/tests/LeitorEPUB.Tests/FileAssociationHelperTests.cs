using System;
using LeitorEPUB.Helpers;
using Microsoft.Win32;
using Xunit;

namespace LeitorEPUB.Tests;

public class FileAssociationHelperTests
{
    [Fact]
    public void RegisterCore_AtualizaEntradaAntigaDeAbrirCom()
    {
        var root = $@"Software\LeitorEPUB.Tests\{Guid.NewGuid():N}";
        var classes = root + @"\Classes";
        try
        {
            using (var stale = Registry.CurrentUser.CreateSubKey(
                classes + @"\Applications\LeitorEPUB.exe\shell\open\command"))
            {
                stale.SetValue(null, "\"C:\\Copias\\Antigas\\LeitorEPUB.exe\" \"%1\"");
            }

            var executable = @"C:\Apps\Leitor EPUB\LeitorEPUB.exe";
            var registered = FileAssociationHelper.RegisterCore(
                executable,
                classes,
                root + @"\Capabilities",
                root + @"\RegisteredApplications",
                out var error);

            Assert.True(registered, error);
            Assert.Null(error);

            using (var legacy = Registry.CurrentUser.OpenSubKey(
                classes + @"\Applications\LeitorEPUB.exe\shell\open\command"))
            {
                Assert.Equal($"\"{executable}\" \"%1\"", legacy?.GetValue(null)?.ToString());
            }

            using (var legacyKey = Registry.CurrentUser.OpenSubKey(
                classes + @"\Applications\LeitorEPUB.exe"))
            {
                Assert.Equal("LeitorEPUB", legacyKey?.GetValue("FriendlyAppName")?.ToString());
            }

            using (var progId = Registry.CurrentUser.OpenSubKey(
                classes + @"\LeitorEPUB.Epub\shell\open\command"))
            {
                Assert.Equal($"\"{executable}\" \"%1\"", progId?.GetValue(null)?.ToString());
            }

            using (var extension = Registry.CurrentUser.OpenSubKey(classes + @"\.epub"))
            {
                Assert.Equal("LeitorEPUB.Epub", extension?.GetValue(null)?.ToString());
            }

            using (var capabilities = Registry.CurrentUser.OpenSubKey(
                root + @"\Capabilities\FileAssociations"))
            {
                Assert.Equal("LeitorEPUB.Epub", capabilities?.GetValue(".epub")?.ToString());
            }

            using (var registeredApps = Registry.CurrentUser.OpenSubKey(
                root + @"\RegisteredApplications"))
            {
                Assert.Equal(root + @"\Capabilities", registeredApps?.GetValue("LeitorEPUB")?.ToString());
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void RegisterCore_RecusaExecutavelVazio()
    {
        var root = $@"Software\LeitorEPUB.Tests\{Guid.NewGuid():N}";
        try
        {
            var registered = FileAssociationHelper.RegisterCore(
                "   ",
                root + @"\Classes",
                root + @"\Capabilities",
                root + @"\RegisteredApplications",
                out var error);

            Assert.False(registered);
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
        }
    }
}
