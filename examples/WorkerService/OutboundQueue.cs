using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WorkerService
{
    public sealed class QueuedMessage
    {
        public string Id { get; set; }

        public string From { get; set; }

        /// <summary>
        /// The domain that all of the recipients belong to.
        /// </summary>
        public string Domain { get; set; }

        public List<string> Recipients { get; set; }

        public DateTime CreatedUtc { get; set; }

        public DateTime NextAttemptUtc { get; set; }

        public int Attempts { get; set; }
    }

    public sealed class OutboundQueue
    {
        readonly string _path;

        public OutboundQueue(SmtpServerSettings settings)
        {
            _path = settings.QueuePath;
        }

        /// <summary>
        /// Queue a message, with an entry for each of the recipient domains.
        /// </summary>
        public async Task EnqueueAsync(string from, IEnumerable<string> recipients, byte[] message, CancellationToken cancellationToken)
        {
            var domains = recipients.GroupBy(recipient => recipient.Substring(recipient.LastIndexOf('@') + 1), StringComparer.OrdinalIgnoreCase);

            foreach (var domain in domains)
            {
                var entry = new QueuedMessage
                {
                    Id = Guid.NewGuid().ToString("N"),
                    From = from,
                    Domain = domain.Key,
                    Recipients = domain.ToList(),
                    CreatedUtc = DateTime.UtcNow,
                    NextAttemptUtc = DateTime.UtcNow
                };

                // the entry is written last, as that is what makes the message visible to the delivery service
                await Maildir.WriteToDiskAsync(MessagePath(entry), message, cancellationToken);
                await SaveAsync(entry, cancellationToken);
            }
        }

        public IEnumerable<QueuedMessage> GetDue()
        {
            return Directory.EnumerateFiles(_path, "*.json")
                .Select(path => JsonSerializer.Deserialize<QueuedMessage>(File.ReadAllBytes(path)))
                .Where(entry => entry.NextAttemptUtc <= DateTime.UtcNow)
                .OrderBy(entry => entry.NextAttemptUtc)
                .ToList();
        }

        public async Task SaveAsync(QueuedMessage entry, CancellationToken cancellationToken)
        {
            var path = EntryPath(entry);

            await Maildir.WriteToDiskAsync(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(entry), cancellationToken);

            File.Move(path + ".tmp", path, true);
        }

        public void Remove(QueuedMessage entry)
        {
            File.Delete(EntryPath(entry));
            File.Delete(MessagePath(entry));
        }

        public string MessagePath(QueuedMessage entry)
        {
            return Path.Combine(_path, entry.Id + ".eml");
        }

        string EntryPath(QueuedMessage entry)
        {
            return Path.Combine(_path, entry.Id + ".json");
        }
    }
}
