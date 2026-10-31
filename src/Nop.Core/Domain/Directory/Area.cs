using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Nop.Core.Domain.Localization;

namespace Nop.Core.Domain.Directory
{
   public partial class Area : BaseEntity, ILocalizedEntity
    {
       public string Name { get; set; }
       public int HeadID { get; set; }
       public int LV { get; set; }
       public string Family { get; set; }
       public int OrderID { get; set; }
       
    }
}
