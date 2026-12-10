using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using PiscinerosAPI.DTOs;
using PiscinerosAPI.Models;
using PiscinerosAPI.Services;
using Microsoft.AspNetCore.RateLimiting;

namespace PiscinerosAPI.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class AuthController : ControllerBase
    {
        private const int CodigoExpiracionMinutos = 15;
        private const int MaxIntentosCodigo = 5;
        private const int CooldownReenvioSegundos = 60;

        private readonly UserManager<IdentityUser> _userManager;
        private readonly IConfiguration _configuration;
        private readonly ApplicationDbContext _context;
        private readonly IEmailService _emailService;

        // Inyectamos el UserManager (para revisar la BD), la Configuración, el Contexto y el Servicio de Correo
        public AuthController(
            UserManager<IdentityUser> userManager,
            IConfiguration configuration,
            ApplicationDbContext context,
            IEmailService emailService)
        {
            _userManager = userManager;
            _configuration = configuration;
            _context = context;
            _emailService = emailService;
        }

        [EnableRateLimiting("login-policy")]
        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] LoginDto model)
        {
            // 1. Buscamos si existe un usuario con ese correo
            var user = await _userManager.FindByEmailAsync(model.Email);

            // 2. Verificamos que el usuario exista y que la contraseña coincida
            if (user != null && await _userManager.CheckPasswordAsync(user, model.Password))
            {
                // 3. Obtenemos los roles del usuario (ej. "Administrador" o "Tecnico")
                var userRoles = await _userManager.GetRolesAsync(user);

                // 4. Creamos los "Claims" (Datos que irán dentro de la pulsera VIP)
                var authClaims = new List<Claim>
                {
                    new Claim(ClaimTypes.NameIdentifier, user.Id), // El ID interno del usuario
                    new Claim(ClaimTypes.Email, user.Email ?? string.Empty),
                    new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()), // Un ID único para este token
                };

                if (!string.IsNullOrEmpty(user.SecurityStamp))
                {
                    authClaims.Add(new Claim("SecurityStamp", user.SecurityStamp));
                }

                // Si es un técnico, verificamos que siga activo y agregamos su ID
                if (userRoles.Contains("Tecnico"))
                {
                    var tecnico = _context.Tecnicos.FirstOrDefault(t => t.IdentityUserId == user.Id);
                    if (tecnico == null || !tecnico.Activo)
                    {
                        return Unauthorized(new { mensaje = "Correo o contraseña incorrectos." });
                    }
                    authClaims.Add(new Claim("TecnicoId", tecnico.Id.ToString()));
                }

                // Agregamos cada rol que tenga el usuario al Token
                foreach (var userRole in userRoles)
                {
                    authClaims.Add(new Claim(ClaimTypes.Role, userRole));
                }

                // 5. Preparamos la llave criptográfica
                var authSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_configuration["Jwt:Key"]));

                // 6. Construimos el Token JWT
                var token = new JwtSecurityToken(
                    issuer: _configuration["Jwt:Issuer"],
                    audience: _configuration["Jwt:Audience"],
                    expires: DateTime.UtcNow.AddHours(10), // El token durará 10 horas (UTC)
                    claims: authClaims,
                    signingCredentials: new SigningCredentials(authSigningKey, SecurityAlgorithms.HmacSha256)
                );

                // 7. Devolvemos el Token al frontend (Angular)
                return Ok(new
                {
                    token = new JwtSecurityTokenHandler().WriteToken(token),
                    expiration = token.ValidTo,
                    roles = userRoles // Enviamos los roles por separado por si Angular quiere mostrarlos u ocultar botones
                });
            }

            // Si falla el correo o la contraseña, devolvemos un error 401 Unauthorized
            return Unauthorized(new { mensaje = "Correo o contraseña incorrectos." });
        }

        [EnableRateLimiting("forgot-password-policy")]
        [HttpPost("forgot-password")]
        public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordDto model)
        {
            const string mensajeGenerico = "Si el correo está registrado, recibirás un código de verificación en los próximos minutos.";

            var emailNormalizado = model.Email.Trim();
            var user = await _userManager.FindByEmailAsync(emailNormalizado);

            if (user == null || string.IsNullOrEmpty(user.Email))
            {
                return Ok(new { mensaje = mensajeGenerico });
            }

            // Si es técnico, verificamos que siga activo antes de permitir recuperación
            var roles = await _userManager.GetRolesAsync(user);
            if (roles.Contains("Tecnico"))
            {
                var tecnico = await _context.Tecnicos
                    .AsNoTracking()
                    .FirstOrDefaultAsync(t => t.IdentityUserId == user.Id);

                if (tecnico == null || !tecnico.Activo)
                {
                    return Ok(new { mensaje = mensajeGenerico });
                }
            }

            // Cooldown por cuenta (evita email bombing contra una misma cuenta desde múltiples IPs)
            var limiteCooldown = DateTime.UtcNow.AddSeconds(-CooldownReenvioSegundos);
            var envioReciente = await _context.PasswordResetCodes
                .AsNoTracking()
                .AnyAsync(c => c.UserId == user.Id && c.CreatedAtUtc > limiteCooldown);

            if (envioReciente)
            {
                return Ok(new { mensaje = mensajeGenerico });
            }

            // Invalidar códigos anteriores no utilizados de este usuario
            var codigosPrevios = await _context.PasswordResetCodes
                .Where(c => c.UserId == user.Id && !c.Used)
                .ToListAsync();

            foreach (var previo in codigosPrevios)
            {
                previo.Used = true;
            }

            // Generar código criptográfico de 6 dígitos
            var codigo = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();

            var registro = new PasswordResetCode
            {
                UserId = user.Id,
                CodeHash = CalcularHashSha256(codigo),
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(CodigoExpiracionMinutos),
                Attempts = 0,
                Used = false,
                CreatedAtUtc = DateTime.UtcNow
            };

            _context.PasswordResetCodes.Add(registro);
            await _context.SaveChangesAsync();

            await _emailService.EnviarCodigoRecuperacionAsync(user.Email, codigo, CodigoExpiracionMinutos);

            return Ok(new { mensaje = mensajeGenerico });
        }

        [EnableRateLimiting("reset-password-policy")]
        [HttpPost("reset-password")]
        public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordDto model)
        {
            const string mensajeInvalido = "El código es inválido o ha expirado.";

            var emailNormalizado = model.Email.Trim();
            var user = await _userManager.FindByEmailAsync(emailNormalizado);

            if (user == null)
            {
                return BadRequest(new { mensaje = mensajeInvalido });
            }

            // Si es técnico, verificamos que siga activo
            var roles = await _userManager.GetRolesAsync(user);
            if (roles.Contains("Tecnico"))
            {
                var tecnico = await _context.Tecnicos
                    .AsNoTracking()
                    .FirstOrDefaultAsync(t => t.IdentityUserId == user.Id);

                if (tecnico == null || !tecnico.Activo)
                {
                    return BadRequest(new { mensaje = mensajeInvalido });
                }
            }

            var ahoraUtc = DateTime.UtcNow;
            var registroCodigo = await _context.PasswordResetCodes
                .Where(c => c.UserId == user.Id && !c.Used && c.ExpiresAtUtc > ahoraUtc)
                .OrderByDescending(c => c.CreatedAtUtc)
                .FirstOrDefaultAsync();

            if (registroCodigo == null || registroCodigo.Attempts >= MaxIntentosCodigo)
            {
                return BadRequest(new { mensaje = mensajeInvalido });
            }

            var hashIngresado = CalcularHashSha256(model.Codigo.Trim());
            var esValido = CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(registroCodigo.CodeHash),
                Encoding.UTF8.GetBytes(hashIngresado));

            if (!esValido)
            {
                // Incremento atómico en SQL para evitar condiciones de carrera bajo peticiones simultáneas
                await _context.PasswordResetCodes
                    .Where(c => c.Id == registroCodigo.Id && !c.Used)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(c => c.Attempts, c => c.Attempts + 1)
                        .SetProperty(c => c.Used, c => c.Attempts + 1 >= MaxIntentosCodigo));

                return BadRequest(new { mensaje = mensajeInvalido });
            }

            // Restablecer contraseña usando el flujo oficial de ASP.NET Core Identity
            var identityToken = await _userManager.GeneratePasswordResetTokenAsync(user);
            var resultado = await _userManager.ResetPasswordAsync(user, identityToken, model.NuevaPassword);

            if (!resultado.Succeeded)
            {
                return BadRequest(new
                {
                    mensaje = "La nueva contraseña no cumple los requisitos mínimos (al menos 6 caracteres y un número).",
                    errores = resultado.Errors.Select(e => e.Description)
                });
            }

            registroCodigo.Used = true;
            await _context.SaveChangesAsync();

            return Ok(new { mensaje = "Tu contraseña ha sido restablecida correctamente." });
        }

        private static string CalcularHashSha256(string texto)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(texto));
            return Convert.ToHexString(bytes);
        }
    }
}
