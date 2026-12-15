using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace KristalLauncher
{
    internal sealed class NotificationAccount
    {
        internal readonly string UserName;
        internal readonly int AccountId;
        internal readonly int PlayerId;
        internal readonly string Credential;
        internal readonly string DeviceId;

        internal NotificationAccount(string userName, int accountId, int playerId, string credential, string deviceId)
        {
            UserName = userName;
            AccountId = accountId;
            PlayerId = playerId;
            Credential = credential;
            DeviceId = deviceId;
        }
    }

    internal sealed class GameNotification
    {
        public string Title { get; private set; }
        public string Description { get; private set; }
        public string Age { get; private set; }
        public bool IsNew { get; private set; }

        internal GameNotification(string title, string description, string age, bool isNew)
        {
            Title = title;
            Description = description;
            Age = age;
            IsNew = isNew;
        }
    }

    internal sealed class GameNotificationPage
    {
        internal readonly List<GameNotification> Entries;
        internal readonly int Total;
        internal readonly int Offset;
        internal readonly int Size;

        internal GameNotificationPage(List<GameNotification> entries, int total, int offset, int size)
        {
            Entries = entries;
            Total = total;
            Offset = offset;
            Size = size;
        }
    }

    internal sealed class GameNotifications
    {
        private const int PageSize = 10;
        private const string PasswordSalt = "mI29fmAnxgTs";
        private static readonly Uri LoginUrl = new Uri("https://www.boomlings.com/database/accounts/loginGJAccount.php");
        private static readonly Uri NotificationsUrl = new Uri("https://www.boomlings.com/database/getGJNotifications.php");
        private static readonly Uri ProfileUrl = new Uri("https://www.boomlings.com/database/getGJUserInfo20.php");
        private static readonly HttpClient SharedClient = CreateClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            SslProtocols = SslProtocols.Tls12
        });
        private readonly HttpClient client;

        internal GameNotifications(HttpMessageHandler transport = null)
        {
            client = transport == null ? SharedClient : CreateClient(transport);
        }

        internal async Task<NotificationAccount> ConnectAsync(string userName, SecureString password, CancellationToken cancel)
        {
            if (userName.Length < 3 || password.Length < 6)
                throw new InvalidOperationException(UiLanguage.Text("Escribe el usuario y la contraseña de tu cuenta de Geometry Dash."));

            string credential = HashPassword(password);
            string deviceId = CreateDeviceId();
            string response = await Post(LoginUrl, new Dictionary<string, string>
            {
                { "userName", userName }, { "gjp2", credential }, { "udid", deviceId },
                { "secret", "Wmfv3899gc9" }, { "gameVersion", "22" }, { "binaryVersion", "51" }, { "dvs", "3" }
            }, cancel).ConfigureAwait(false);

            string[] parts = response.Split(',');
            int account, player;
            if (parts.Length != 2 || !ReadNumber(parts[0], out account) || account == 0 ||
                !ReadNumber(parts[1], out player) || player == 0)
            {
                if (response == "-11" || response == "-8" || response == "-9")
                    throw new InvalidOperationException(UiLanguage.Text("Geometry Dash no aceptó el usuario o la contraseña."));
                throw new InvalidOperationException(UiLanguage.Text("Geometry Dash no pudo conectar la cuenta. Inténtalo de nuevo."));
            }
            return new NotificationAccount(userName, account, player, credential, deviceId);
        }

        internal async Task<GameNotificationPage> FetchAsync(NotificationAccount account, int page, CancellationToken cancel)
        {
            string response = await Post(NotificationsUrl, new Dictionary<string, string>
            {
                { "accountID", Number(account.AccountId) }, { "gjp2", account.Credential },
                { "uuid", Number(account.PlayerId) }, { "udid", account.DeviceId },
                { "page", Number(page) }, { "total", Number(PageSize) },
                { "gameVersion", "22" }, { "binaryVersion", "51" }, { "dvs", "3" }, { "secret", "Wmfd2893gb7" }
            }, cancel).ConfigureAwait(false);

            if (response == "-1")
                throw new InvalidOperationException(UiLanguage.Text("Geometry Dash no devolvió las notificaciones. Puedes actualizar o volver a iniciar sesión desde Perfil."));
            return Parse(response);
        }

        internal async Task<GameProfile> FetchProfileAsync(int accountId, CancellationToken cancel)
        {
            string response = await Post(ProfileUrl, new Dictionary<string, string>
            {
                { "targetAccountID", Number(accountId) }, { "gameVersion", "22" }, { "binaryVersion", "51" },
                { "dvs", "3" }, { "secret", "Wmfd2893gb7" }
            }, cancel).ConfigureAwait(false);
            return GameProfile.Parse(response, accountId);
        }

        internal static GameNotificationPage Parse(string response)
        {
            if (response == "-2")
                return new GameNotificationPage(new List<GameNotification>(), 0, 0, PageSize);

            var sections = response.Split('#');
            if (sections.Length < 2)
                throw new InvalidDataException();

            string[] pagination = sections[1].Split(':');
            int total, offset, size;
            if (pagination.Length < 3 || !ReadNumber(pagination[0], out total) ||
                !ReadNumber(pagination[1], out offset) || !ReadNumber(pagination[2], out size) || size == 0)
                throw new InvalidDataException();

            var entries = new List<GameNotification>();
            foreach (string record in sections[0].Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] fields = record.Split(':');
                var values = new Dictionary<string, string>();
                for (int i = 0; i + 1 < fields.Length; i += 2)
                    values[fields[i]] = fields[i + 1];

                if (!values.ContainsKey("4") && !values.ContainsKey("5"))
                    continue;

                string title = Decode(Field(values, "4"));
                string description = Decode(Field(values, "5"));
                if (title.Length == 0 && description.Length == 0)
                    continue;

                entries.Add(new GameNotification(title.Length > 0 ? title : UiLanguage.Text("Notificación"),
                    description, Field(values, "6"), Field(values, "7") == "1"));
            }

            if (entries.Count == 0 && sections[0].Length > 0)
                throw new InvalidDataException();
            return new GameNotificationPage(entries, total, offset, size);
        }

        private async Task<string> Post(Uri address, Dictionary<string, string> fields, CancellationToken cancel)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Post, address))
            {
                request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoStore = true };
                request.Content = new FormUrlEncodedContent(fields);
                using (var response = await client.SendAsync(request, cancel).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    return (await response.Content.ReadAsStringAsync().ConfigureAwait(false)).Trim('\uFEFF', ' ', '\r', '\n', '\t');
                }
            }
        }

        private static HttpClient CreateClient(HttpMessageHandler transport)
        {
            return new HttpClient(transport)
            {
                Timeout = TimeSpan.FromSeconds(12),
                MaxResponseContentBufferSize = 256 * 1024
            };
        }

        private static string HashPassword(SecureString password)
        {
            var chars = new char[password.Length + PasswordSalt.Length];
            IntPtr raw = Marshal.SecureStringToGlobalAllocUnicode(password);
            byte[] text = null;
            try
            {
                Marshal.Copy(raw, chars, 0, password.Length);
                PasswordSalt.CopyTo(0, chars, password.Length, PasswordSalt.Length);
                text = Encoding.UTF8.GetBytes(chars);
                using (var sha = SHA1.Create())
                    return BitConverter.ToString(sha.ComputeHash(text)).Replace("-", string.Empty).ToLowerInvariant();
            }
            finally
            {
                Marshal.ZeroFreeGlobalAllocUnicode(raw);
                Array.Clear(chars, 0, chars.Length);
                if (text != null) Array.Clear(text, 0, text.Length);
            }
        }

        private static string CreateDeviceId()
        {
            var data = new byte[4];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(data);
            return "NoUDID_" + Number((int)(BitConverter.ToUInt32(data, 0) % 1000000000));
        }

        private static string Decode(string value)
        {
            try { return NewsFeed.ReadText(value).Trim(); }
            catch (FormatException) { return string.Empty; }
            catch (DecoderFallbackException) { return string.Empty; }
        }

        private static string Field(Dictionary<string, string> values, string key)
        {
            string value;
            return values.TryGetValue(key, out value) ? value : string.Empty;
        }

        private static string Number(int number) { return number.ToString(CultureInfo.InvariantCulture); }

        private static bool ReadNumber(string text, out int number)
        {
            return int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out number);
        }
    }
}
