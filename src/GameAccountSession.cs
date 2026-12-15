using System;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace KristalLauncher
{
    internal sealed class GameAccountSession
    {
        private readonly GameNotifications service;
        private readonly NotificationAccountStore store;

        internal NotificationAccount Account { get; private set; }
        internal string StorageMessage { get; private set; }
        internal event EventHandler Changed;

        internal GameAccountSession(GameNotifications service, NotificationAccountStore store)
        {
            this.service = service;
            this.store = store;

            try { Account = store.Read(); }
            catch (Exception error)
            {
                if (!IsStorageError(error)) throw;
                StorageMessage = UiLanguage.Text("No se pudo recuperar tu sesión guardada. Vuelve a iniciar sesión.");
            }
        }

        internal async Task SignInAsync(string userName, SecureString password, bool remember, CancellationToken cancellation)
        {
            var connected = await service.ConnectAsync(userName, password, cancellation);
            cancellation.ThrowIfCancellationRequested();

            StorageMessage = null;
            try
            {
                if (remember)
                    store.Save(connected);
                else
                    store.Forget();
            }
            catch (Exception error)
            {
                if (!IsStorageError(error)) throw;
                StorageMessage = UiLanguage.Text("La sesión está activa. Ocurrió un problema al actualizar la sesión guardada.");
            }

            Account = connected;
            NotifyChanged();
        }

        internal void SignOut()
        {
            try { store.Forget(); }
            catch (Exception error)
            {
                if (!IsStorageError(error)) throw;
                throw new InvalidOperationException(UiLanguage.Text("No se pudo eliminar tu sesión guardada. Inténtalo de nuevo."), error);
            }

            Account = null;
            StorageMessage = null;
            NotifyChanged();
        }

        private void NotifyChanged()
        {
            var handler = Changed;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        private static bool IsStorageError(Exception error)
        {
            return error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                error is SecurityException || error is CryptographicException;
        }
    }
}
