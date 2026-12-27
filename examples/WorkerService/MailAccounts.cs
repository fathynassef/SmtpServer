using System;
using System.Collections.Generic;
using System.IO;

namespace WorkerService
{
    public sealed class MailAccounts
    {
        const string Scheme = "{BLF-CRYPT}";

        // verified when the account doesn't exist, so that the response time doesn't reveal which accounts do
        static readonly string DummyHash = BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString(), 11);

        readonly string _path;

        /// <summary>
        /// Constructor.
        /// </summary>
        /// <param name="settings">The server settings.</param>
        public MailAccounts(SmtpServerSettings settings)
        {
            _path = settings.UsersPath;

            Read();
        }

        /// <summary>
        /// Returns a value indicating whether the account exists.
        /// </summary>
        /// <param name="address">The full email address of the account.</param>
        /// <returns>true if the account exists, false if not.</returns>
        public bool Exists(string address)
        {
            return Read().ContainsKey(address);
        }

        /// <summary>
        /// Returns a value indicating whether the password is correct for the account.
        /// </summary>
        /// <param name="address">The full email address of the account.</param>
        /// <param name="password">The password to verify.</param>
        /// <returns>true if the account exists and the password matches, false if not.</returns>
        public bool Verify(string address, string password)
        {
            var exists = Read().TryGetValue(address, out var hash);

            return BCrypt.Net.BCrypt.Verify(password, exists ? hash : DummyHash) && exists;
        }

        // the file is small and read per command, so account changes apply without a restart
        Dictionary<string, string> Read()
        {
            var accounts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var line in File.ReadAllLines(_path))
            {
                var parts = line.Split(':');

                if (parts.Length >= 2 && parts[1].StartsWith(Scheme, StringComparison.Ordinal))
                {
                    accounts[parts[0]] = parts[1].Substring(Scheme.Length);
                }
            }

            return accounts;
        }
    }
}
