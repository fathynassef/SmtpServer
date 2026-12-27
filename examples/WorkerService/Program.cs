using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SmtpServer;
using SmtpServer.Authentication;
using SmtpServer.Storage;

namespace WorkerService
{
    public class Program
    {
        public static void Main(string[] args)
        {
            CreateHostBuilder(args).Build().Run();
        }

        public static IHostBuilder CreateHostBuilder(string[] args) =>
            Host.CreateDefaultBuilder(args)
                .ConfigureServices(
                    (hostContext, services) =>
                    {
                        var settings = hostContext.Configuration.GetSection("SmtpServer").Get<SmtpServerSettings>();
                        var isMailServer = string.IsNullOrEmpty(settings.Domain) == false;

                        services.AddSingleton(settings);

                        if (isMailServer)
                        {
                            services.AddSingleton<MailAccounts>();
                            services.AddSingleton<Maildir>();
                            services.AddSingleton<OutboundQueue>();
                            services.AddSingleton<IUserAuthenticator, AccountAuthenticator>();
                            services.AddSingleton<IMailboxFilter, AccountMailboxFilter>();
                            services.AddSingleton<IMessageStore, MailMessageStore>();
                            services.AddHostedService<DeliveryService>();
                        }
                        else
                        {
                            services.AddTransient<IMessageStore, ConsoleMessageStore>();
                        }

                        services.AddSingleton(
                            provider =>
                            {
                                var certificate = string.IsNullOrEmpty(settings.CertificatePath)
                                    ? null
                                    : new PemCertificateFactory(settings.CertificatePath, settings.CertificateKeyPath);

                                var builder = new SmtpServerOptionsBuilder()
                                    .ServerName(settings.ServerName)
                                    .MaxMessageSize(settings.MaxMessageSize, MaxMessageSizeHandling.Strict);

                                foreach (var port in settings.Ports ?? Array.Empty<int>())
                                {
                                    builder.Endpoint(endpoint => endpoint.Port(port).Certificate(certificate));
                                }

                                if (certificate == null && (settings.SubmissionPorts?.Length > 0 || settings.SecurePorts?.Length > 0))
                                {
                                    throw new InvalidOperationException("SubmissionPorts and SecurePorts require SmtpServer:CertificatePath to be set.");
                                }

                                foreach (var port in settings.SubmissionPorts ?? Array.Empty<int>())
                                {
                                    builder.Endpoint(endpoint => endpoint.Port(port).Certificate(certificate).AuthenticationRequired());
                                }

                                foreach (var port in settings.SecurePorts ?? Array.Empty<int>())
                                {
                                    builder.Endpoint(endpoint => endpoint.Port(port, true).Certificate(certificate).AuthenticationRequired(isMailServer));
                                }

                                return new SmtpServer.SmtpServer(builder.Build(), provider.GetRequiredService<IServiceProvider>());
                            });

                        services.AddHostedService<Worker>();
                    });
    }
}
