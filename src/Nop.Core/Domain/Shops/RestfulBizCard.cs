using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Nop.Core.Domain.Shops
{
    public class ShopRestfulEntity : RestfulEntity
    {
       public Shop WapperShop { get; set; }
  
    }
   public class RestfulBizCard :RestfulEntity
    {
        public int Vip { get; set; }
        public string ShortDescription { get; set; }
        public bool BeRegister { get; set; }
        public int ShopCategoryId { get; set; }
        public string Url { get; set; }
        public string Cardpicfile { get; set; }
        public string ShopName { get; set; }
        public string ShopOwner { get; set; }
        public int ShopOwnerId { get; set; }
        public string ShopTel { get; set; }
        public string ShopEmail { get; set; }
        public string ShopQq { get; set; }
        public double Longitude { get; set; }
        public double Latitude { get; set; }
        public string PositionName { get; set; }
       
    }
}
