using System.Collections.Generic;
using Nop.Core.Domain.Common;

namespace Nop.Core.Domain.Shops
{
    public partial class ShopStorage : BaseEntity,ITreeBase
    {
        private ICollection<ShjStorageEntity> _sHjStorageEntitys;
        public virtual ICollection<ShjStorageEntity> ShjStorageEntitys
        {
            get { return _sHjStorageEntitys ?? (_sHjStorageEntitys = new List<ShjStorageEntity>()); }
            protected set { _sHjStorageEntitys = value; }
        }
        public string Name { get; set; }
        public ITreeBase Parent { get ; set ; }
    }
}
