using System;
using System.Collections.Generic;
using System.IO;

namespace EyetrackerGlasses.Core
{
    /// <summary>
    /// Хранилище настроек в XML-файле.
    /// </summary>
    public class XmlSettingsStore<TSettings> : ISettingsStore<TSettings>
        where TSettings : class, new()
    {
        private readonly string _path;
        private readonly bool _atomicWrite;

        /// <param name="path">Полный путь к файлу настроек.</param>
        public XmlSettingsStore(string path, bool atomicWrite = false)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Путь к файлу настроек не задан.", nameof(path));

            _path = path;
            _atomicWrite = atomicWrite;
        }

        /// <inheritdoc />
        public TSettings? Read()
        {
            if (!File.Exists(_path))
                return null;

            return XmlSerialization.Deserialize<TSettings>(_path);
        }

        /// <inheritdoc />
        public bool Write(TSettings settings)
        {
            if (settings == null)
                return false;

            try
            {
                string? directory = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                if (!_atomicWrite)
                    return XmlSerialization.Serialize(_path, settings);

                string temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
                try
                {
                    if (!XmlSerialization.Serialize(temporary, settings))
                        return false;

                    File.Move(temporary, _path, overwrite: true);
                    return true;
                }
                finally
                {
                    File.Delete(temporary);
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

       
    }
}
