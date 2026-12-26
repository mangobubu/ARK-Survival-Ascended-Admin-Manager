using System.Security.Cryptography;
using System.Text;

namespace ArkAdmin.Settings;

internal sealed class AdminPasswordStore(string directory)
{
    private readonly string _path = Path.Combine(directory, "admin-password.dat");

    // A missing file means remembering is off. A saved empty password keeps the checkbox on.
    public string? Load()
    {
        byte[] encrypted;
        try { encrypted = File.ReadAllBytes(_path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser));
    }

    public void Save(string? password)
    {
        if (password is null)
        {
            try { File.Delete(_path); }
            catch (DirectoryNotFoundException) { }
            return;
        }

        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(directory);
        string temporaryPath = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(temporaryPath, encrypted);
            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally { File.Delete(temporaryPath); }
    }
}
