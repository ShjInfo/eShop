using Nop.Core.Domain.Shops;

namespace Nop.Core.Domain.Configuration
{
    /// <summary>
    /// Represents a setting
    /// </summary>
    public partial class Setting : ShopAsset
    {
        //public Setting() { }
        
        //public Setting(string name, string value, int shopId = 0) {
        //    this.Name = name;
        //    this.Value = value;
        //    this.ShopId = shopId;
        //}
        
        /// <summary>
        /// Gets or sets the name
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Gets or sets the value
        /// </summary>
        public string Value { get; set; }

        /// <summary>
        /// Gets or sets the store for which this setting is valid. 0 is set when the setting is for all stores
        /// </summary>
        //public int? ShopId { get; set; }

        public override string ToString()
        {
            return Name;
        }
        //public virtual Shop Shop { get; set; }
    }
}
