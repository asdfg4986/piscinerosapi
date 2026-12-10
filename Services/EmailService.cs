using Azure.Storage.Blobs;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using MimeKit;
using PiscinerosAPI.Models;
using System.Net;
using System.Net.Http;

namespace PiscinerosAPI.Services
{
    public class EmailService : IEmailService
    {
        private readonly IConfiguration _configuration;
        private readonly HttpClient _httpClient;

        public EmailService(IConfiguration configuration, HttpClient httpClient)
        {
            _configuration = configuration;
            _httpClient = httpClient;
        }

        public async Task EnviarReciboAsync(Visita visita)
        {
            if (visita.Cliente == null)
            {
                throw new ArgumentException("La visita debe tener un cliente asociado para enviar el recibo.");
            }

            var correoDestino = visita.Cliente.Correo;
            if (string.IsNullOrEmpty(correoDestino))
            {
                // Si el cliente no tiene correo, no enviamos nada.
                return;
            }

            var emailMessage = new MimeMessage();

            // Configurar remitente (desde appsettings o env vars)
            var remitenteNombre = _configuration["Smtp:SenderName"] ?? "Piscineros";
            var remitenteEmail = _configuration["Smtp:SenderEmail"] ?? "no-reply@piscineros.cl";
            emailMessage.From.Add(new MailboxAddress(remitenteNombre, remitenteEmail));
            
            // Configurar destinatario
            emailMessage.To.Add(new MailboxAddress(visita.Cliente.Nombre, correoDestino));
            
            emailMessage.Subject = $"Recibo de Visita - {visita.FechaVisita:dd/MM/yyyy} - Piscineros";

            var builder = new BodyBuilder();

            // Aquí podemos definir la URL del logo en el futuro
            string logoUrl = _configuration["Piscineros:LogoUrl"] ?? "";
            string logoHtml = !string.IsNullOrEmpty(logoUrl) ? $"<img src=\"{logoUrl}\" alt=\"Piscineros Logo\" style=\"max-width: 200px; margin-bottom: 20px;\" /><br/>" : "";

            string nombreSeguro = WebUtility.HtmlEncode(visita.Cliente.Nombre);
            string direccionSegura = WebUtility.HtmlEncode(visita.Cliente.Direccion);
            string comunaSegura = WebUtility.HtmlEncode(visita.Cliente.Comuna);
            string observacionesSeguras = string.IsNullOrWhiteSpace(visita.Observaciones) ? "Sin Observaciones" : WebUtility.HtmlEncode(visita.Observaciones);

            // Cuerpo del correo en HTML (Sin el precio/monto según indicaciones)
            builder.HtmlBody = $@"
                <div style='font-family: Arial, sans-serif; color: #333;'>
                    {logoHtml}
                    <h2>Recibo de Visita Finalizada</h2>
                    <p>Hola <strong>{nombreSeguro}</strong>,</p>
                    <p>Te informamos que hemos finalizado exitosamente el trabajo en tu piscina.</p>
                    <hr/>
                    <h3>Detalles del Trabajo</h3>
                    <ul>
                        <li><strong>Fecha:</strong> {visita.FechaVisita:dd/MM/yyyy HH:mm}</li>
                        <li><strong>Dirección:</strong> {direccionSegura}, {comunaSegura}</li>
                        <li><strong>Observaciones:</strong> {observacionesSeguras}</li>
                    </ul>
                    <h3>Tareas Realizadas</h3>
                    <ul>
                        {(visita.Cloro ? "<li>Regulación de cloro</li>" : "")}
                        {(visita.Ph ? "<li>Regulación de PH</li>" : "")}
                        {(visita.Retrolavado ? "<li>Retrolavado y enjuague de filtro</li>" : "")}
                        {(visita.Canastillos ? "<li>Limpieza de canastillos</li>" : "")}
                        {(visita.Aspirado ? "<li>Aspirado</li>" : "")}
                        {(visita.Cepillado ? "<li>Cepillado</li>" : "")}
                        {(visita.Llaves ? "<li>Devolución de llaves</li>" : "")}
                        {(visita.Llenando ? "<li>Se deja llenando</li>" : "")}
                        {(!visita.Cloro && !visita.Ph && !visita.Retrolavado && !visita.Canastillos && !visita.Aspirado && !visita.Cepillado && !visita.Llaves && !visita.Llenando ? "<li><i>No se marcaron tareas específicas</i></li>" : "")}
                    </ul>
                    <hr/>
                    <p>Adjunto a este correo encontrarás una fotografía del estado de tu piscina al finalizar el trabajo.</p>
                    <p>Gracias por preferir a Piscineros.</p>
                </div>
            ";

            // Descargar y adjuntar la foto si existe y pertenece a nuestro Azure Blob Storage (defensa contra SSRF)
            if (!string.IsNullOrEmpty(visita.FotoUrl) && EsUrlDeBlobPermitida(visita.FotoUrl))
            {
                try
                {
                    var imageBytes = await _httpClient.GetByteArrayAsync(visita.FotoUrl);
                    builder.Attachments.Add("Piscina_Finalizada.jpg", imageBytes, ContentType.Parse("image/jpeg"));
                }
                catch (Exception ex)
                {
                    // Si falla la descarga de la imagen, registramos el error pero podríamos seguir enviando el correo sin adjunto (o lanzar excepción)
                    Console.WriteLine($"Error al descargar la foto para adjuntar: {ex.Message}");
                }
            }

            // Descargar y adjuntar la firma si existe y pertenece a nuestro Azure Blob Storage (defensa contra SSRF)
            if (!string.IsNullOrEmpty(visita.FirmaClienteUrl) && EsUrlDeBlobPermitida(visita.FirmaClienteUrl))
            {
                try
                {
                    var firmaBytes = await _httpClient.GetByteArrayAsync(visita.FirmaClienteUrl);
                    builder.Attachments.Add("Firma_Cliente.png", firmaBytes, ContentType.Parse("image/png"));
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Error al descargar la firma para adjuntar: {ex.Message}");
                }
            }

            emailMessage.Body = builder.ToMessageBody();

            await EnviarCorreoSmtpAsync(emailMessage);
        }

        public async Task EnviarCodigoRecuperacionAsync(string correoDestino, string codigo, int minutosExpiracion = 15)
        {
            if (string.IsNullOrWhiteSpace(correoDestino))
            {
                return;
            }

            var emailMessage = new MimeMessage();

            var remitenteNombre = _configuration["Smtp:SenderName"] ?? "Piscineros";
            var remitenteEmail = _configuration["Smtp:SenderEmail"] ?? "no-reply@piscineros.cl";
            emailMessage.From.Add(new MailboxAddress(remitenteNombre, remitenteEmail));
            emailMessage.To.Add(MailboxAddress.Parse(correoDestino));
            emailMessage.Subject = "Código de recuperación de contraseña - Piscineros";

            string logoUrl = _configuration["Piscineros:LogoUrl"] ?? "";
            string logoHtml = !string.IsNullOrEmpty(logoUrl)
                ? $"<img src=\"{logoUrl}\" alt=\"Piscineros Logo\" style=\"max-width: 200px; margin-bottom: 20px;\" /><br/>"
                : "";
            string codigoSeguro = WebUtility.HtmlEncode(codigo);

            var frontendUrl = (_configuration["FrontendUrl"] ?? "http://localhost:4200").TrimEnd('/');
            var resetUrl = $"{frontendUrl}/recuperar-contrasena?email={Uri.EscapeDataString(correoDestino)}&codigo={Uri.EscapeDataString(codigo)}";
            var resetUrlSeguro = WebUtility.HtmlEncode(resetUrl);

            var builder = new BodyBuilder
            {
                HtmlBody = $@"
                    <div style='font-family: Arial, sans-serif; color: #333; max-width: 520px;'>
                        {logoHtml}
                        <h2>Recuperación de Contraseña</h2>
                        <p>Recibimos una solicitud para restablecer la contraseña de tu cuenta en <strong>Piscineros</strong>.</p>
                        <p>Puedes hacer clic en el siguiente botón para ir directamente a restablecer tu contraseña:</p>
                        <div style='text-align: center; margin: 24px 0;'>
                            <a href='{resetUrlSeguro}' style='background-color: #0d6efd; color: #ffffff; text-decoration: none; padding: 12px 24px; border-radius: 6px; font-weight: bold; display: inline-block;'>
                                Restablecer Contraseña
                            </a>
                        </div>
                        <p>O si prefieres, ingresa manualmente este código de verificación en la página:</p>
                        <div style='background-color: #f4f6f8; border: 1px solid #d0d7de; border-radius: 6px; padding: 16px; text-align: center; margin: 20px 0;'>
                            <span style='font-size: 28px; font-weight: bold; letter-spacing: 6px; color: #0d6efd;'>{codigoSeguro}</span>
                        </div>
                        <p>Este código expirará en <strong>{minutosExpiracion} minutos</strong> y es de un solo uso.</p>
                        <p style='font-size: 12px; color: #666; word-break: break-all;'>Si el botón no funciona, copia y pega este enlace en tu navegador:<br/>{resetUrlSeguro}</p>
                        <hr/>
                        <p style='font-size: 12px; color: #666;'>Si no solicitaste restablecer tu contraseña, puedes ignorar este correo de forma segura.</p>
                    </div>
                "
            };

            emailMessage.Body = builder.ToMessageBody();

            await EnviarCorreoSmtpAsync(emailMessage);
        }

        private bool EsUrlDeBlobPermitida(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return false;

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;

            var connectionString = _configuration.GetConnectionString("AzureStorage");
            if (string.IsNullOrWhiteSpace(connectionString))
                return false;

            try
            {
                var blobServiceClient = new BlobServiceClient(connectionString);
                var hostPermitido = blobServiceClient.Uri.Host;
                return string.Equals(uri.Host, hostPermitido, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private async Task EnviarCorreoSmtpAsync(MimeMessage emailMessage)
        {
            var smtpHost = _configuration["Smtp:Host"];
            var smtpPortString = _configuration["Smtp:Port"];
            var smtpUser = _configuration["Smtp:User"];
            var smtpPass = _configuration["Smtp:Password"];

            // Si no hay configuración SMTP, simplemente no hacemos el envío real (útil para dev local si no han seteado variables)
            if (string.IsNullOrEmpty(smtpHost) || string.IsNullOrEmpty(smtpUser) || string.IsNullOrEmpty(smtpPass))
            {
                Console.WriteLine("Advertencia: No hay configuración SMTP. El correo no fue enviado realmente.");
                return;
            }

            int smtpPort = int.TryParse(smtpPortString, out var port) ? port : 587;

            using (var client = new SmtpClient())
            {
                await client.ConnectAsync(smtpHost, smtpPort, SecureSocketOptions.StartTls);
                await client.AuthenticateAsync(smtpUser, smtpPass);
                await client.SendAsync(emailMessage);
                await client.DisconnectAsync(true);
            }
        }
    }
}
