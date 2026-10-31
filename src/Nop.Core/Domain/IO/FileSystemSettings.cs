using Nop.Core.Configuration;

namespace Nop.Core.Domain.IO
{
    public class FileSystemSettings : ISettings
    {
        public string DirectoryName { get; set; }
    }
}