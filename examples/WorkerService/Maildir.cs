using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace WorkerService
{
    public sealed class Maildir
    {
        readonly SmtpServerSettings _settings;

        public Maildir(SmtpServerSettings settings)
        {
            _settings = settings;
        }

        /// <summary>
        /// Deliver a message to the account's inbox.
        /// </summary>
        /// <param name="address">The address of an existing account.</param>
        /// <param name="message">The message content.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task which performs the operation.</returns>
        public async Task DeliverAsync(string address, byte[] message, CancellationToken cancellationToken)
        {
            var root = Path.Combine(_settings.MailPath, address.ToLowerInvariant(), "Maildir");

            foreach (var name in new[] { "tmp", "new", "cur" })
            {
                Directory.CreateDirectory(Path.Combine(root, name));
            }

            var fileName = $"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.{Guid.NewGuid():N}.{_settings.ServerName}";
            var path = Path.Combine(root, "tmp", fileName);

            await WriteToDiskAsync(path, message, cancellationToken);

            File.Move(path, Path.Combine(root, "new", fileName));
        }

        /// <summary>
        /// Write a file and flush it to the disk, so the message isn't lost once it has been acknowledged.
        /// </summary>
        internal static async Task WriteToDiskAsync(string path, byte[] content, CancellationToken cancellationToken)
        {
            await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);

            await stream.WriteAsync(content, cancellationToken);

            stream.Flush(true);
        }
    }
}
