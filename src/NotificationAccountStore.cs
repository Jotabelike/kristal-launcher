using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace KristalLauncher
{
    internal sealed class NotificationAccountStore
    {
        private const int MaxFileBytes = 8192;
        private readonly string path;

        internal NotificationAccountStore(string path = null)
        {
            this.path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Kristal Launcher", "notifications.session");
        }

        internal NotificationAccount Read()
        {
            byte[] encrypted;
            try
            {
                using (var input = File.OpenRead(path))
                {
                    if (input.Length <= 0 || input.Length > MaxFileBytes)
                        throw new InvalidDataException();
                    using (var buffer = new MemoryStream())
                    {
                        input.CopyTo(buffer);
                        encrypted = buffer.ToArray();
                    }
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }

            byte[] clear = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            try
            {
                using (var input = new MemoryStream(clear))
                using (var reader = new BinaryReader(input, Encoding.UTF8))
                {
                    if (reader.ReadByte() != 1)
                        throw new InvalidDataException();
                    var account = new NotificationAccount(reader.ReadString(), reader.ReadInt32(), reader.ReadInt32(),
                        reader.ReadString(), reader.ReadString());
                    if (account.AccountId <= 0 || account.PlayerId <= 0 || account.Credential.Length != 40 ||
                        string.IsNullOrWhiteSpace(account.UserName) || string.IsNullOrWhiteSpace(account.DeviceId))
                        throw new InvalidDataException();
                    return account;
                }
            }
            finally { Array.Clear(clear, 0, clear.Length); }
        }

        internal void Save(NotificationAccount account)
        {
            byte[] encrypted;
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer, Encoding.UTF8))
            {
                writer.Write((byte)1);
                writer.Write(account.UserName);
                writer.Write(account.AccountId);
                writer.Write(account.PlayerId);
                writer.Write(account.Credential);
                writer.Write(account.DeviceId);
                writer.Flush();
                byte[] clear = buffer.GetBuffer();
                try { encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser); }
                finally { Array.Clear(clear, 0, clear.Length); }
            }

            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temporary, encrypted);
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal void Forget()
        {
            try { File.Delete(path); }
            catch (DirectoryNotFoundException) { }
        }
    }
}
