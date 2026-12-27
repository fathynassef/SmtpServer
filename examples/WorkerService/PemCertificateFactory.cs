using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using SmtpServer;

namespace WorkerService
{
    public sealed class PemCertificateFactory : ICertificateFactory
    {
        readonly string _certificatePath;
        readonly string _keyPath;
        readonly object _lock = new object();
        X509Certificate2 _certificate;
        DateTime _certificateLastWriteTimeUtc;

        /// <summary>
        /// Constructor.
        /// </summary>
        /// <param name="certificatePath">The PEM file containing the certificate (and optionally its chain), e.g. certbot's fullchain.pem.</param>
        /// <param name="keyPath">The PEM file containing the private key, e.g. certbot's privkey.pem.</param>
        public PemCertificateFactory(string certificatePath, string keyPath)
        {
            _certificatePath = certificatePath;
            _keyPath = keyPath;

            GetServerCertificate(null);
        }

        /// <summary>
        /// Returns the certificate to use for the session, reloading it from disk when the certificate file has changed (e.g. after a renewal).
        /// </summary>
        /// <param name="sessionContext">The session context.</param>
        /// <returns>The certificate to use when starting a TLS session.</returns>
        public X509Certificate GetServerCertificate(ISessionContext sessionContext)
        {
            lock (_lock)
            {
                var lastWriteTimeUtc = File.GetLastWriteTimeUtc(_certificatePath);

                if (_certificate == null || lastWriteTimeUtc != _certificateLastWriteTimeUtc)
                {
                    _certificate = X509Certificate2.CreateFromPemFile(_certificatePath, _keyPath);
                    _certificateLastWriteTimeUtc = lastWriteTimeUtc;
                }

                return _certificate;
            }
        }
    }
}
