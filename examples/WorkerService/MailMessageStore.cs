using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using MimeKit;
using MimeKit.Cryptography;
using MimeKit.Utils;
using SmtpServer;
using SmtpServer.Mail;
using SmtpServer.Net;
using SmtpServer.Protocol;
using SmtpServer.Storage;

namespace WorkerService
{
    public sealed class MailMessageStore : MessageStore
    {
        static readonly HeaderId[] SignedHeaders =
        {
            HeaderId.From, HeaderId.To, HeaderId.Cc, HeaderId.Subject, HeaderId.Date, HeaderId.MessageId,
            HeaderId.ReplyTo, HeaderId.InReplyTo, HeaderId.References, HeaderId.MimeVersion, HeaderId.ContentType
        };

        readonly SmtpServerSettings _settings;
        readonly Maildir _maildir;
        readonly OutboundQueue _queue;
        readonly ILogger<MailMessageStore> _logger;

        public MailMessageStore(SmtpServerSettings settings, Maildir maildir, OutboundQueue queue, ILogger<MailMessageStore> logger)
        {
            _settings = settings;
            _maildir = maildir;
            _queue = queue;
            _logger = logger;
        }

        /// <summary>
        /// Save the message to the inbox of the local recipients and queue it for the others.
        /// </summary>
        /// <param name="context">The session context.</param>
        /// <param name="transaction">The SMTP message transaction to store.</param>
        /// <param name="buffer">The buffer that contains the message content.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The response to return to the client.</returns>
        public override async Task<SmtpResponse> SaveAsync(ISessionContext context, IMessageTransaction transaction, ReadOnlySequence<byte> buffer, CancellationToken cancellationToken)
        {
            var id = Guid.NewGuid().ToString("N");
            var isAuthenticated = context.Authentication.IsAuthenticated;
            var from = transaction.From.AsAddress() ?? string.Empty;
            var content = buffer.ToArray();

            try
            {
                if (isAuthenticated)
                {
                    content = PrepareSubmission(content, context.Authentication.User, out var error);

                    if (error != null)
                    {
                        return new SmtpResponse(SmtpReplyCode.MailboxNameNotAllowed, error);
                    }
                }

                content = AddTraceHeaders(content, context, id);

                var recipients = transaction.To
                    .Select(mailbox => mailbox.AsAddress())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToLookup(address => address.EndsWith("@" + _settings.Domain, StringComparison.OrdinalIgnoreCase));

                await _queue.EnqueueAsync(from, recipients[false], content, cancellationToken);

                foreach (var recipient in recipients[true])
                {
                    var returnPath = Encoding.UTF8.GetBytes($"Return-Path: <{from}>\r\nDelivered-To: {recipient}\r\n");

                    await _maildir.DeliverAsync(recipient, returnPath.Concat(content).ToArray(), cancellationToken);
                }

                _logger.LogInformation("Accepted {Id} from {From} to {Recipients}", id, from, string.Join(", ", transaction.To.Select(mailbox => mailbox.AsAddress())));

                return new SmtpResponse(SmtpReplyCode.Ok, $"queued as {id}");
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Failed to store {Id} from {From}", id, from);

                // a temporary failure, so that the client tries again
                return new SmtpResponse(SmtpReplyCode.Aborted, "local error, try again later");
            }
        }

        /// <summary>
        /// Validate, complete and DKIM sign a message that was submitted by one of the accounts.
        /// </summary>
        byte[] PrepareSubmission(byte[] content, string user, out string error)
        {
            MimeMessage message;
            try
            {
                message = MimeMessage.Load(new MemoryStream(content));
            }
            catch (FormatException)
            {
                error = "the message is not valid";
                return null;
            }

            // The From address is left to the sender's choice, so an account can
            // send as any address. DKIM still signs with this server's own domain
            // (_settings.Domain) below, so a From on another domain won't align for
            // DMARC and may be spam-foldered or rejected by the recipient. A single
            // From mailbox is still required — the signer reads exactly one.
            if (message.Headers.Count(header => header.Id == HeaderId.From) != 1 || message.From.Mailboxes.Count() != 1)
            {
                error = "the message must have exactly one From address";
                return null;
            }

            error = null;

            if (message.Headers.Contains(HeaderId.Date) == false)
            {
                message.Date = DateTimeOffset.UtcNow;
            }

            if (string.IsNullOrEmpty(message.MessageId))
            {
                message.MessageId = MimeUtils.GenerateMessageId(_settings.Domain);
            }

            message.Headers.RemoveAll(HeaderId.Bcc);

            // the signature would break if a relay had to change the encoding
            message.Prepare(EncodingConstraint.SevenBit);

            var signer = new DkimSigner(_settings.DkimKeyPath, _settings.Domain, _settings.DkimSelector)
            {
                HeaderCanonicalizationAlgorithm = DkimCanonicalizationAlgorithm.Relaxed,
                BodyCanonicalizationAlgorithm = DkimCanonicalizationAlgorithm.Relaxed
            };

            var options = FormatOptions.Default.Clone();
            options.NewLineFormat = NewLineFormat.Dos;

            signer.Sign(options, message, SignedHeaders.Where(header => message.Headers.Contains(header)).ToList());

            using var stream = new MemoryStream();
            message.WriteTo(options, stream);

            return stream.ToArray();
        }

        byte[] AddTraceHeaders(byte[] content, ISessionContext context, string id)
        {
            var protocol = "ESMTP" + (context.Pipe.IsSecure ? "S" : "") + (context.Authentication.IsAuthenticated ? "A" : "");

            // don't disclose the address that an account is connecting from
            var source = context.Authentication.IsAuthenticated
                ? "authenticated client"
                : $"[{((IPEndPoint)context.Properties[EndpointListener.RemoteEndPointKey]).Address}]";

            var header = $"Received: from {source}\r\n\tby {_settings.ServerName} with {protocol} id {id};\r\n\t{DateUtils.FormatDate(DateTimeOffset.UtcNow)}\r\n";

            return Encoding.ASCII.GetBytes(header).Concat(content).ToArray();
        }
    }
}
