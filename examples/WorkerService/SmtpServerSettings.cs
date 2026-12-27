namespace WorkerService
{
    public sealed class SmtpServerSettings
    {
        /// <summary>
        /// The name the server uses to identify itself, e.g. in the greeting and EHLO response.
        /// </summary>
        public string ServerName { get; set; }

        /// <summary>
        /// Plain ports; these offer STARTTLS when a certificate is configured.
        /// </summary>
        public int[] Ports { get; set; }

        /// <summary>
        /// Submission ports (e.g. 587); STARTTLS and a login are required, so these need a certificate.
        /// </summary>
        public int[] SubmissionPorts { get; set; }

        /// <summary>
        /// Implicit TLS ports (e.g. 465); these require a certificate, and a login when <see cref="Domain"/> is set.
        /// </summary>
        public int[] SecurePorts { get; set; }

        /// <summary>
        /// Optional PEM certificate file (e.g. certbot's fullchain.pem).
        /// </summary>
        public string CertificatePath { get; set; }

        /// <summary>
        /// PEM private key file for <see cref="CertificatePath"/> (e.g. certbot's privkey.pem).
        /// </summary>
        public string CertificateKeyPath { get; set; }

        /// <summary>
        /// The domain to host mail for. When this is not set, messages are only written to the console.
        /// </summary>
        public string Domain { get; set; }

        /// <summary>
        /// The accounts file, one "user@domain:{BLF-CRYPT}hash" per line (shared with Dovecot).
        /// </summary>
        public string UsersPath { get; set; }

        /// <summary>
        /// The directory containing a Maildir for each account.
        /// </summary>
        public string MailPath { get; set; }

        /// <summary>
        /// The directory containing the messages that are waiting to be sent to other servers.
        /// </summary>
        public string QueuePath { get; set; }

        /// <summary>
        /// The PEM private key used to DKIM sign outgoing messages.
        /// </summary>
        public string DkimKeyPath { get; set; }

        /// <summary>
        /// The DKIM selector, i.e. the public key is published at {selector}._domainkey.{domain}.
        /// </summary>
        public string DkimSelector { get; set; }

        /// <summary>
        /// The maximum message size in bytes.
        /// </summary>
        public int MaxMessageSize { get; set; } = 26214400;
    }
}
