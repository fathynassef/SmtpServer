using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DnsClient;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MimeKit;
using MimeKit.Utils;

namespace WorkerService
{
    /// <summary>
    /// Sends the queued messages directly to the mail servers of the recipients.
    /// </summary>
    public sealed class DeliveryService : BackgroundService
    {
        static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
        const int MaxDeliveries = 20;
        static readonly TimeSpan MaxAge = TimeSpan.FromDays(3);
        static readonly int[] RetryMinutes = { 1, 5, 15, 30, 60, 120, 240 };

        readonly SmtpServerSettings _settings;
        readonly OutboundQueue _queue;
        readonly Maildir _maildir;
        readonly ILogger<DeliveryService> _logger;
        readonly LookupClient _dns = new LookupClient();

        public DeliveryService(SmtpServerSettings settings, OutboundQueue queue, Maildir maildir, ILogger<DeliveryService> logger)
        {
            _settings = settings;
            _queue = queue;
            _maildir = maildir;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var active = new Dictionary<string, Task>();

            while (stoppingToken.IsCancellationRequested == false)
            {
                try
                {
                    foreach (var id in active.Where(delivery => delivery.Value.IsCompleted).Select(delivery => delivery.Key).ToList())
                    {
                        active.Remove(id);
                    }

                    // a slow server only holds up its own messages, the others are still picked up on the next poll
                    foreach (var entry in _queue.GetDue().Where(entry => active.ContainsKey(entry.Id) == false).Take(MaxDeliveries - active.Count))
                    {
                        active[entry.Id] = TryProcessAsync(entry, stoppingToken);
                    }
                }
                catch (Exception exception)
                {
                    _logger.LogError(exception, "Failed to read the queue");
                }

                await Task.WhenAny(Task.Delay(PollInterval, stoppingToken));
            }

            await Task.WhenAll(active.Values);
        }

        async Task TryProcessAsync(QueuedMessage entry, CancellationToken cancellationToken)
        {
            try
            {
                await ProcessAsync(entry, cancellationToken);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Failed to process {Id}", entry.Id);
            }
        }

        async Task ProcessAsync(QueuedMessage entry, CancellationToken cancellationToken)
        {
            var failures = new Dictionary<string, string>();
            string error;

            try
            {
                error = await DeliverAsync(entry, failures, cancellationToken);
            }
            catch (Exception exception)
            {
                error = exception.Message;
            }

            // from here on the outcome has to be recorded, even when stopping, or the message would be sent twice

            // anything that wasn't delivered or permanently rejected is still in the recipients
            if (entry.Recipients.Count > 0 && DateTime.UtcNow - entry.CreatedUtc > MaxAge)
            {
                entry.Recipients.ForEach(recipient => failures[recipient] = $"Gave up after {MaxAge.TotalDays} days: {error}");
                entry.Recipients.Clear();
            }

            if (failures.Count > 0)
            {
                _logger.LogWarning("Delivery of {Id} failed: {Failures}", entry.Id, string.Join("; ", failures.Select(failure => $"{failure.Key}: {failure.Value}")));

                await BounceAsync(entry, failures);
            }

            if (entry.Recipients.Count == 0)
            {
                _queue.Remove(entry);
                return;
            }

            entry.NextAttemptUtc = DateTime.UtcNow.AddMinutes(RetryMinutes[Math.Min(entry.Attempts, RetryMinutes.Length - 1)]);
            entry.Attempts++;

            _logger.LogWarning("Delivery of {Id} to {Domain} deferred until {NextAttemptUtc:u}: {Error}", entry.Id, entry.Domain, entry.NextAttemptUtc, error);

            await _queue.SaveAsync(entry, CancellationToken.None);
        }

        /// <summary>
        /// Attempt to deliver the message, removing the recipients that have been dealt with from the entry.
        /// </summary>
        /// <param name="entry">The entry to deliver.</param>
        /// <param name="failures">The recipients that were permanently rejected, and why.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The last temporary error, if any.</returns>
        async Task<string> DeliverAsync(QueuedMessage entry, Dictionary<string, string> failures, CancellationToken cancellationToken)
        {
            var (hosts, dnsFailure) = await ResolveAsync(entry.Domain, cancellationToken);

            if (dnsFailure != null)
            {
                Reject(entry.Recipients.ToList(), dnsFailure);
                return null;
            }

            var message = await MimeMessage.LoadAsync(_queue.MessagePath(entry), cancellationToken);
            string error = null;

            foreach (var host in hosts)
            {
                using var client = new SmtpClient { LocalDomain = _settings.ServerName, Timeout = 60000 };

                try
                {
                    await ConnectAsync(client, host, cancellationToken);
                }
                catch (Exception exception) when (cancellationToken.IsCancellationRequested == false)
                {
                    error = $"{host}: {exception.Message}";
                    continue;
                }

                var recipients = entry.Recipients.Select(recipient => new MailboxAddress(string.Empty, recipient)).ToList();
                var request = new DeliveryRequest(message, new MailboxAddress(string.Empty, entry.From), recipients);
                string response = null;

                try
                {
                    var result = await client.SendAsync(FormatOptions.Default, request, cancellationToken);

                    response = result.ResponseText;
                }
                catch (Exception exception) when (cancellationToken.IsCancellationRequested == false)
                {
                    error = $"{host}: {exception.Message}";

                    // the message as a whole was refused, rather than a recipient
                    if (request.Refused.Count < recipients.Count && exception is SmtpCommandException command && (int)command.StatusCode >= 500)
                    {
                        Reject(entry.Recipients.ToList(), $"{host}: {(int)command.StatusCode} {command.Message}");
                        return null;
                    }
                }

                var refused = request.Refused;

                if (response != null)
                {
                    var delivered = entry.Recipients.Where(recipient => refused.ContainsKey(recipient) == false).ToList();

                    if (delivered.Count > 0)
                    {
                        _logger.LogInformation("Delivered {Id} to {Recipients} via {Host}: {Response}", entry.Id, string.Join(", ", delivered), host, response);

                        delivered.ForEach(recipient => entry.Recipients.Remove(recipient));
                    }
                }

                foreach (var recipient in refused)
                {
                    error = $"{host}: {(int)recipient.Value.StatusCode} {recipient.Value.ResponseText}";

                    if ((int)recipient.Value.StatusCode >= 500)
                    {
                        Reject(new[] { recipient.Key }, error);
                    }
                }

                await TryDisconnectAsync(client, cancellationToken);

                if (entry.Recipients.Count == 0)
                {
                    return null;
                }
            }

            return error;

            void Reject(IEnumerable<string> recipients, string reason)
            {
                foreach (var recipient in recipients)
                {
                    failures[recipient] = reason;
                    entry.Recipients.Remove(recipient);
                }
            }
        }

        async Task<(IReadOnlyList<string> Hosts, string Failure)> ResolveAsync(string domain, CancellationToken cancellationToken)
        {
            var name = new IdnMapping().GetAscii(domain);
            var result = await _dns.QueryAsync(name, QueryType.MX, cancellationToken: cancellationToken);

            if (result.Header.ResponseCode == DnsHeaderResponseCode.NotExistentDomain)
            {
                return (null, $"The domain {domain} does not exist");
            }

            if (result.HasError)
            {
                throw new InvalidOperationException($"MX lookup for {domain} failed: {result.ErrorMessage}");
            }

            var hosts = result.Answers.MxRecords()
                .OrderBy(record => record.Preference)
                .Select(record => record.Exchange.Value.TrimEnd('.'))
                .ToList();

            if (hosts.Count == 1 && hosts[0].Length == 0)
            {
                return (null, $"The domain {domain} does not accept mail");
            }

            // without an MX record, mail goes to the domain itself
            return (hosts.Count > 0 ? hosts : new List<string> { name }, null);
        }

        static async Task ConnectAsync(SmtpClient client, string host, CancellationToken cancellationToken)
        {
            // TLS between mail servers is opportunistic, as many don't have a certificate that can be verified
            client.ServerCertificateValidationCallback = (sender, certificate, chain, errors) => true;
            client.CheckCertificateRevocation = false;

            try
            {
                await client.ConnectAsync(host, 25, SecureSocketOptions.StartTlsWhenAvailable, cancellationToken);
            }
            catch (SslHandshakeException)
            {
                await client.ConnectAsync(host, 25, SecureSocketOptions.None, cancellationToken);
            }
        }

        static async Task TryDisconnectAsync(SmtpClient client, CancellationToken cancellationToken)
        {
            try
            {
                await client.DisconnectAsync(true, cancellationToken);
            }
            catch (Exception)
            {
                // the outcome of the message is already known
            }
        }

        /// <summary>
        /// Tell the sender which recipients the message couldn't be delivered to. The sender is always one of the accounts.
        /// </summary>
        async Task BounceAsync(QueuedMessage entry, Dictionary<string, string> failures)
        {
            var original = await MimeMessage.LoadAsync(_queue.MessagePath(entry));

            var status = new MessageDeliveryStatus();
            status.StatusGroups.Add(new HeaderList { { "Reporting-MTA", $"dns; {_settings.ServerName}" } });

            foreach (var failure in failures)
            {
                status.StatusGroups.Add(new HeaderList
                {
                    { "Final-Recipient", $"rfc822; {failure.Key}" },
                    { "Action", "failed" },
                    { "Status", "5.0.0" },
                    { "Diagnostic-Code", $"smtp; {failure.Value.ReplaceLineEndings(" ")}" }
                });
            }

            var text = "Your message could not be delivered to:\r\n\r\n" + string.Join("\r\n", failures.Select(failure => $"{failure.Key}\r\n    {failure.Value}"));

            var bounce = new MimeMessage
            {
                Subject = "Undelivered: " + original.Subject,
                MessageId = MimeUtils.GenerateMessageId(_settings.Domain),
                InReplyTo = original.MessageId,
                Body = new MultipartReport("delivery-status") { new TextPart("plain") { Text = text }, status, new MessagePart { Message = original } }
            };
            bounce.From.Add(new MailboxAddress("Mail Delivery System", $"mailer-daemon@{_settings.Domain}"));
            bounce.To.Add(new MailboxAddress(string.Empty, entry.From));
            bounce.Headers.Add("Auto-Submitted", "auto-replied");

            using var stream = new MemoryStream();
            await bounce.WriteToAsync(stream);

            await _maildir.DeliverAsync(entry.From, stream.ToArray(), CancellationToken.None);
        }

        /// <summary>
        /// Records the recipients that are refused, instead of failing the message for all of them.
        /// </summary>
        sealed class DeliveryRequest : SmtpSendRequest
        {
            public DeliveryRequest(MimeMessage message, MailboxAddress sender, IEnumerable<MailboxAddress> recipients) : base(message, sender, recipients) { }

            public Dictionary<string, SmtpResponse> Refused { get; } = new Dictionary<string, SmtpResponse>();

            public override void OnRecipientNotAccepted(MailboxAddress recipient, SmtpResponse response)
            {
                Refused[recipient.Address] = response;
            }
        }
    }
}
