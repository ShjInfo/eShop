using System;
using System.Collections.Generic;
using Nop.Core.Domain.Customers;

namespace Nop.Core.Domain.Security
{
   public class CustomerVerify : BaseEntity
    {
        public byte[] Rand { get; set; }
        public DateTime expire { get; set; }
        public Guid CustomerGuid { get; set; }
        public DateTime issue { get; set; }
	    public string agent { get; set; }
	    public string SubjectDn { get; set; }
	    public byte[] InternalPassword { get; set;}
        public byte[] UpdateTime { get; set; }

        public Person customer;
        
    }
}
