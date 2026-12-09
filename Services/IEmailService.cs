using PiscinerosAPI.Models;

namespace PiscinerosAPI.Services
{
    public interface IEmailService
    {
        Task EnviarReciboAsync(Visita visita);
        Task EnviarCodigoRecuperacionAsync(string correoDestino, string codigo, int minutosExpiracion = 15);
    }
}
