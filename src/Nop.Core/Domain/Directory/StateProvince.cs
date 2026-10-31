
using System.Collections;
using System.Collections.Generic;
using Nop.Core.Domain.Localization;

namespace Nop.Core.Domain.Directory
{
    /// <summary>
    /// Represents a state/province
    /// </summary>
    public partial class StateProvince : BaseEntity, ILocalizedEntity
    {
        /// <summary>
        /// Gets or sets the country identifier
        /// </summary>
        public int CountryId { get; set; }

        /// <summary>
        /// Gets or sets the name
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// Gets or sets the abbreviation
        /// </summary>
        public string Abbreviation { get; set; }

        public string Code { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the entity is published
        /// </summary>
        public bool Published { get; set; }

        /// <summary>
        /// Gets or sets the display order
        /// </summary>
        public int DisplayOrder { get; set; }

        /// <summary>
        /// Gets or sets the country
        /// </summary>
        public virtual Country Country { get; set; }

        private ICollection<City> _cities { get; set; }
        public ICollection<City> Cities {
            get { return _cities ?? (_cities = new List<City>()); }
            protected set { _cities = value; }
        } 
    }

    public partial class City : BaseEntity, ILocalizedEntity
    {
        public int StateProvinceId { get; set; }
        public virtual StateProvince StateProvince { get; set; }
        public string Code { get; set; }
        public string Abbreviation { get; set; }

        public string Name { get; set; }
        public string ProvinceCode { get; set; }
        public int DisplayOrder { get; set; }
        private ICollection<District> _districts { get; set; }

        public ICollection<District> Districts
        {
            get { return _districts ?? (_districts = new List<District>()); }
            protected set { _districts = value; }
        }
    }

    public partial class District : BaseEntity, ILocalizedEntity
    {
        public int CityId { get; set; }
        public virtual City City { get; set; }
        public string Code { get; set; }
        public string Name { get; set;}
        public string Abbreviation { get; set; }
        public string CityCode { get; set; }
        public int DisplayOrder { get; set; }
    }
}
