using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace PiscinerosAPI.Services
{
    public class AzureBlobImageService : IImageService
    {
        private const long MaxFileSizeBytes = 5 * 1024 * 1024; // 5 MB

        private static readonly Dictionary<string, string> ExtensionesPermitidas = new(StringComparer.OrdinalIgnoreCase)
        {
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".png"] = "image/png",
            [".webp"] = "image/webp"
        };

        private static readonly HashSet<string> ContentTypesPermitidos = new(StringComparer.OrdinalIgnoreCase)
        {
            "image/jpeg",
            "image/png",
            "image/webp"
        };

        private readonly string _connectionString;
        private readonly IWebHostEnvironment _env;

        public AzureBlobImageService(IConfiguration configuration, IWebHostEnvironment env)
        {
            _connectionString = configuration.GetConnectionString("AzureStorage")
                ?? throw new InvalidOperationException("Falta ConnectionStrings:AzureStorage");
            _env = env;
        }

        public async Task<string> SubirImagenAsync(IFormFile archivo, string carpeta)
        {
            if (archivo == null || archivo.Length == 0)
                throw new ArgumentException("El archivo está vacío o es nulo.");

            if (archivo.Length > MaxFileSizeBytes)
                throw new ArgumentException("El archivo supera el tamaño máximo permitido de 5 MB.");

            var extension = Path.GetExtension(archivo.FileName);
            if (string.IsNullOrEmpty(extension) || !ExtensionesPermitidas.TryGetValue(extension, out var contentTypeNormalizado))
                throw new ArgumentException("Formato de imagen no permitido. Solo se aceptan JPG, PNG o WebP.");

            if (!string.IsNullOrEmpty(archivo.ContentType) && !ContentTypesPermitidos.Contains(archivo.ContentType))
                throw new ArgumentException("Tipo de contenido (MIME) no permitido.");

            using var stream = archivo.OpenReadStream();
            if (!EsFirmaBinariaDeImagenValida(stream, extension))
                throw new ArgumentException("El contenido del archivo no corresponde a una imagen válida.");

            stream.Position = 0;

            // El nombre del contenedor en Azure Storage suele estar en minúsculas y sin espacios
            var nombreContenedor = carpeta.ToLower();

            // Si estamos en el entorno local (Development), usamos un contenedor separado
            if (_env.IsDevelopment())
            {
                nombreContenedor += "-dev";
            }

            var blobServiceClient = new BlobServiceClient(_connectionString);
            var blobContainerClient = blobServiceClient.GetBlobContainerClient(nombreContenedor);

            // Crea el contenedor si no existe (con acceso público de lectura para las imágenes)
            await blobContainerClient.CreateIfNotExistsAsync(PublicAccessType.Blob);

            // Genera un nombre único con la extensión validada en minúsculas
            var nombreArchivo = $"{Guid.NewGuid()}{extension.ToLowerInvariant()}";
            var blobClient = blobContainerClient.GetBlobClient(nombreArchivo);

            await blobClient.UploadAsync(stream, new BlobHttpHeaders { ContentType = contentTypeNormalizado });

            return blobClient.Uri.ToString();
        }

        private static bool EsFirmaBinariaDeImagenValida(Stream stream, string extension)
        {
            Span<byte> header = stackalloc byte[12];
            var leidos = stream.Read(header);
            if (leidos < 4)
                return false;

            var ext = extension.ToLowerInvariant();
            if (ext is ".jpg" or ".jpeg")
            {
                // JPEG: FF D8 FF
                return header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
            }

            if (ext == ".png")
            {
                // PNG: 89 50 4E 47 0D 0A 1A 0A
                return leidos >= 8
                    && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47
                    && header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A;
            }

            if (ext == ".webp")
            {
                // WebP: RIFF....WEBP
                return leidos >= 12
                    && header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46
                    && header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50;
            }

            return false;
        }
    }
}
