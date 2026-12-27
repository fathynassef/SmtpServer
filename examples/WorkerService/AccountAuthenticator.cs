using System;
using System.Collections.Concurrent;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SmtpServer;
using SmtpServer.Authentication;
using SmtpServer.Net;

namespace WorkerService
{
    public sealed class AccountAuthenticator : UserAuthenticator
    {
        const int MaxFailures = 10;
        static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(15);

        readonly ConcurrentDictionary<IPAddress, (int Count, DateTime ExpiresUtc)> _failures = new();
        readonly MailAccounts _accounts;
        readonly ILogger<AccountAuthenticator> _logger;

        public AccountAuthenticator(MailAccounts accounts, ILogger<AccountAuthenticator> logger)
        {
            _accounts = accounts;
            _logger = logger;
        }

        /// <summary>
        /// Authenticate a user account.
        /// </summary>
        /// <param name="context">The session context.</param>
        /// <param name="user">The user to authenticate.</param>
        /// <param name="password">The password of the user.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>true if the user is authenticated, false if not.</returns>
        public override Task<bool> AuthenticateAsync(ISessionContext context, string user, string password, CancellationToken cancellationToken)
        {
            var address = ((IPEndPoint)context.Properties[EndpointListener.RemoteEndPointKey]).Address;

            // the AUTH command is only hidden on an unsecure connection, a client can still send it
            if (context.Pipe.IsSecure == false || IsBlocked(address))
            {
                return Task.FromResult(false);
            }

            if (_accounts.Verify(user, password))
            {
                _failures.TryRemove(address, out _);

                return Task.FromResult(true);
            }

            _failures.AddOrUpdate(
                address,
                _ => (1, DateTime.UtcNow + FailureWindow),
                (_, failure) => (failure.Count + 1, DateTime.UtcNow + FailureWindow));

            _logger.LogWarning("Login failed from {Address}", address);

            return Task.FromResult(false);
        }

        bool IsBlocked(IPAddress address)
        {
            foreach (var failure in _failures)
            {
                if (failure.Value.ExpiresUtc < DateTime.UtcNow)
                {
                    _failures.TryRemove(failure);
                }
            }

            return _failures.TryGetValue(address, out var value) && value.Count >= MaxFailures;
        }
    }
}
