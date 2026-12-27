using System;
using System.Threading;
using System.Threading.Tasks;
using SmtpServer;
using SmtpServer.Mail;
using SmtpServer.Protocol;
using SmtpServer.Storage;

namespace WorkerService
{
    public sealed class AccountMailboxFilter : MailboxFilter
    {
        readonly MailAccounts _accounts;
        readonly SmtpServerSettings _settings;

        public AccountMailboxFilter(MailAccounts accounts, SmtpServerSettings settings)
        {
            _accounts = accounts;
            _settings = settings;
        }

        /// <summary>
        /// Accounts can only send as themselves, and only accounts can send as the hosted domain.
        /// </summary>
        public override Task<bool> CanAcceptFromAsync(ISessionContext context, IMailbox @from, int size, CancellationToken cancellationToken)
        {
            if (context.Authentication.IsAuthenticated)
            {
                if (string.Equals(@from.AsAddress(), context.Authentication.User, StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(true);
                }

                throw new SmtpResponseException(new SmtpResponse(SmtpReplyCode.MailboxNameNotAllowed, "sender address must match the login"));
            }

            if (IsLocal(@from))
            {
                throw new SmtpResponseException(SmtpResponse.AuthenticationRequired);
            }

            return Task.FromResult(true);
        }

        /// <summary>
        /// Anyone can send to an existing account, but only authenticated sessions can send to other domains.
        /// </summary>
        public override Task<bool> CanDeliverToAsync(ISessionContext context, IMailbox to, IMailbox @from, CancellationToken cancellationToken)
        {
            return Task.FromResult(IsLocal(to) ? _accounts.Exists(to.AsAddress()) : context.Authentication.IsAuthenticated);
        }

        bool IsLocal(IMailbox mailbox)
        {
            return string.Equals(mailbox.Host, _settings.Domain, StringComparison.OrdinalIgnoreCase);
        }
    }
}
