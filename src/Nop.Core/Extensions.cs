

using Nop.Core.Domain.Common;
using Nop.Core.Domain.Customers;
using Nop.Core.Domain.Orders;

namespace Nop.Core
{
    public static class Extensions
    {
        public static bool IsNullOrDefault<T>(this T? value) where T : struct
        {
            return default(T).Equals(value.GetValueOrDefault());
        }
        public static Person Customer(this ReturnRequest returnRequest) {

          return  returnRequest.OrderItem.Order.Person;

            
        }
        public static Address Clone(this Address address) {
            var addr = new Address()
            {
                FirstName = address.FirstName,
                LastName = address.LastName,
                Email = address.Email,
                Company = address.Company,
                Country = address.Country,
                CountryId = address.CountryId,
                StateProvince = address.StateProvince,
                StateProvinceId = address.StateProvinceId,
                City = address.City,
                Address1 = address.Address1,
                Address2 = address.Address2,
                ZipPostalCode = address.ZipPostalCode,
                PhoneNumber = address.PhoneNumber,
                FaxNumber = address.FaxNumber,
                CreatedOnUtc = address.CreatedOnUtc,
                
            };
            return addr;
        }
    }
}
