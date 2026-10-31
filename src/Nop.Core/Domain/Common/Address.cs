using System;
using System.Text;
using Nop.Core.Domain.Directory;
using Nop.Core.Domain.GMap;

namespace Nop.Core.Domain.Common
{
    public class Address : BaseEntity//, ICloneable
    {
        /// <summary>
        /// Gets or sets the first name
        /// </summary>
        public string FirstName { get; set; }

        /// <summary>
        /// Gets or sets the last name
        /// </summary>
        public string LastName { get; set; }

        public int? PositionId { get; set; }
        public AdrPos Position { get; set; }

        /// <summary>
        /// Gets or sets the email
        /// </summary>
        public string Email { get; set; }

        /// <summary>
        /// Gets or sets the company
        /// </summary>
        public string Company { get; set; }

        /// <summary>
        /// Gets or sets the country identifier
        /// </summary>
        public int? CountryId { get; set; }

        /// <summary>
        /// Gets or sets the state/province identifier
        /// </summary>
        public int? StateProvinceId { get; set; }
        
        /// <summary>
        /// Gets or sets the city
        /// </summary>
        public string City { get; set; }

        /// <summary>
        /// Gets or sets the address 1
        /// </summary>
        public string Address1 { get; set; }

        /// <summary>
        /// Gets or sets the address 2
        /// </summary>
        public string Address2 { get; set; }

        /// <summary>
        /// Gets or sets the zip/postal code
        /// </summary>
        public string ZipPostalCode { get; set; }

        /// <summary>
        /// Gets or sets the phone number
        /// </summary>
        public string PhoneNumber { get; set; }

        /// <summary>
        /// Gets or sets the fax number
        /// </summary>
        public string FaxNumber { get; set; }

        /// <summary>
        /// Gets or sets the date and time of instance creation
        /// </summary>
        public DateTime CreatedOnUtc { get; set; }
        
        /// <summary>
        /// Gets or sets the country
        /// </summary>
        public virtual Country Country { get; set; }

        /// <summary>
        /// Gets or sets the state/province
        /// </summary>
        public virtual StateProvince StateProvince { get; set; }
        public override string ToString() {
            var sb = new StringBuilder();
            sb.Append(FirstName);
            sb.Append(LastName);
            sb.Append(string.Format("电话:{0}",PhoneNumber??""));
            if (StateProvinceId != null)
                sb.Append(StateProvince.Name);
            if(City!=null)
                sb.Append(City);
            if(Address1 !=null && Address2 != Address1) sb.Append(Address1);
           sb.Append(Address2);

            return sb.ToString();
        }
        //public object Clone()
        //{
        //    //var pos = new AdrPos
        //    //{
        //    //    Latitude = this.Position.Latitude,
        //    //    Longitude = this.Position.Longitude,
        //    //    Name = this.Position.Name
        //    //};
        //    var addr = new Address()
        //    {
        //        FirstName = this.FirstName,
        //        LastName = this.LastName,
        //        Email = this.Email,
        //        Company = this.Company,
        //        Country = this.Country,
        //        CountryId = this.CountryId,
        //        StateProvince = this.StateProvince,
        //        StateProvinceId = this.StateProvinceId,
        //        City = this.City,
        //        Address1 = this.Address1,
        //        Address2 = this.Address2,
        //        ZipPostalCode = this.ZipPostalCode,
        //        PhoneNumber = this.PhoneNumber,
        //        FaxNumber = this.FaxNumber,
        //        CreatedOnUtc = this.CreatedOnUtc,

        //    };
        //    return addr;
        //}
    }

    public class AddressRestfulWrapper : RestfulEntity
    {
        public Address WrapperAddress { get; set; }
    }
    public class CustomerAddressApiModel : RestfulEntity
    {
        public String CustomerName { get; set; }
        public String Company { get; set; }
        public String Email { get; set; }
        public String Phone { get; set; }
        public String Province { get; set; }
        public String City { get; set; }
        public String District { get; set; }
        public String AddressName { get; set; }
        public String ZipPostalCode { get; set; }
        
    }
}
