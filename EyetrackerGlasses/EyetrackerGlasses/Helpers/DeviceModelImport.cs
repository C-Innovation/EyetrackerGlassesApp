using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace EyetrackerGlasses;

internal static class DeviceModelImport
{
    internal static async Task<XDocument> ReadXmlAsync(Stream stream)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            Async = true,
            IgnoreWhitespace = true,
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = 1024 * 1024
        });
        return await XDocument.LoadAsync(reader, LoadOptions.None, default);
    }

    internal static string Validate(XDocument xml)
    {
        string InvalidXml() => AppResources.GetString("DeviceManagerInvalidModelXml",
            "Invalid model XML. Expected an AiModelParams document with valid values.");

        var root = xml.Root;
        string[] numericFields =
        [
            nameof(AiModelParams.Width), nameof(AiModelParams.Height), nameof(AiModelParams.Channels),
            nameof(AiModelParams.MaxBatchSize), nameof(AiModelParams.NumClasses)
        ];
        if (root?.Name != nameof(AiModelParams) || root.Elements().Count() != numericFields.Length + 1 ||
            root.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)) ||
            root.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration) ||
            root.Elements().Any(field => field.HasElements || field.HasAttributes))
            throw new InvalidDataException(InvalidXml());

        string? name = root.Element(nameof(AiModelParams.ModelName))?.Value;
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() ||
            name is "." or ".." or ".mnn" ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.IndexOfAny("<>:\\/\"|?*".ToCharArray()) >= 0 || name.Any(char.IsControl) ||
            numericFields.Any(field => !int.TryParse(root.Element(field)?.Value, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int value) || value <= 0))
            throw new InvalidDataException(InvalidXml());
        return name.EndsWith(".mnn", StringComparison.OrdinalIgnoreCase) ? name : name + ".mnn";
    }

    internal static async Task InstallAsync(string directory, XDocument metadata, string name, Stream model)
    {
        string modelPath = Path.Combine(directory, name);
        string xmlPath = modelPath + ".xml";
        string modelTemp = modelPath + $".{Guid.NewGuid():N}.tmp";
        string xmlTemp = modelTemp + ".xml";
        bool hasModel = File.Exists(modelPath);
        bool hasMetadata = File.Exists(xmlPath);
        bool publishedModel = false;
        try
        {
            if (hasMetadata)
            {
                await using var existing = File.OpenRead(xmlPath);
                var existingMetadata = await ReadXmlAsync(existing);
                if (!XNode.DeepEquals(metadata.Root, existingMetadata.Root))
                    throw Conflict(name);
            }

            if (hasModel)
            {
                await using var existing = File.OpenRead(modelPath);
                if (existing.Length == 0)
                    throw Conflict(name);
                var sourceHash = await SHA256.HashDataAsync(model);
                var installedHash = await SHA256.HashDataAsync(existing);
                if (!sourceHash.SequenceEqual(installedHash))
                    throw Conflict(name);
            }
            else
            {
                await using var output = new FileStream(modelTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize: 81920, useAsync: true);
                await model.CopyToAsync(output);
                if (output.Length == 0)
                    throw new InvalidDataException(AppResources.GetString("DeviceManagerEmptyModel", "The MNN file is empty."));
            }

            if (!hasMetadata)
            {
                await using var output = new FileStream(xmlTemp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize: 4096, useAsync: true);
                await metadata.SaveAsync(output, SaveOptions.None, default);
            }

            if (!hasModel)
            {
                File.Move(modelTemp, modelPath);
                publishedModel = true;
            }
            if (!hasMetadata)
                File.Move(xmlTemp, xmlPath);
        }
        catch
        {
            if (publishedModel)
                File.Delete(modelPath);
            throw;
        }
        finally
        {
            File.Delete(modelTemp);
            File.Delete(xmlTemp);
        }
    }

    private static IOException Conflict(string name) =>
        new(string.Format(AppResources.GetString("DeviceManagerModelConflict",
            "A different model or XML named {0} already exists in AI."), name));
}
