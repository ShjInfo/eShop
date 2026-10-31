using Nop.Core.Configuration;
using Nop.Core.Data;
using Nop.Core.Domain.Customers;
using Nop.Core.Domain.Shops;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nop.Core.Domain.markets
{
   public enum MoneyStatus
    { 
       UnCertain   = 0,
       Processing  = 1,
       Authentcate = 2,
       Void        = 3
    }
    public  class Money : BaseEntity
    {
        public string Name { get; set; }
        public string ActType { get; set; }
        public MoneyStatus Status { get; set; }
        public DateTime AtDateTime { get; set; }
        public int PersonId { get; set; }
        public int? CustomerId { get; set; }
        public string Rem { get; set; }
        public decimal Value { get; set; }
        public int? GroupKey { get; set; }
        public int? LinkKey { get; set;}
      public DateTime? SettleDateTime { get; set; }
     
        /// <summary>
        /// Gets the product
        /// </summary>
        public virtual Customer Customer
        { get; set; }
        public virtual Person Person { get; set; }
    }
//祥鹄公司公资奖金模型
    public class DistrictConflct
    {
        public Rank NewRank { get; set; }
        public string Province { get; set; }
        public string City { get; set; }
        public string County { get; set; }
    }

    /// <summary>
    /// 湖北祥鹄公司模型描述
    /// </summary>
    public class MoneySetting : ISettings
    {
        //投单保护期
        public int ProtectPeriod { get; set; }
        public int SecondFullLayer { get; set; }
        
        /// <summary>
        /// 首线见点奖
        /// </summary>
        public decimal FirstCountPride { get; set; }
        /// <summary>
        /// 第二线以上，的见点奖增量。
        /// </summary>
        public decimal IncCountPride { get; set; }
        /// <summary>
        /// 见点奖的最高线
        /// </summary>
        public int  MaxLine { get; set; }
        /// <summary>
        /// 见点奖的最大层数
        /// </summary>
        public int MaxCountLayer { get; set; }

        /// <summary>
        /// 第四线及以上见点奖
        /// </summary>
        public decimal FourBeyondCountPride { get; set; }

        /// <summary>
        /// 满层奖
        /// </summary>
        public decimal FullStagePride { get; set; }

        /// <summary>
        /// 隔二层特别奖
        /// </summary>
        public decimal ExtraStagePride { get; set; }
        /// <summary>
        /// 特别奖层数
        /// </summary>
        public decimal ExtraStageLayerNumber { get; set; }
        /// <summary>
        /// 投资额
        /// </summary>
        public decimal FirstPurches { get; set; }
        
        /// <summary>
        /// 重复消费，以全部收入的10%用作重消。以半年1600元为限。
        /// </summary>
        public decimal RepeatConsumerFee { get; set; }//1600
        public decimal RepeatRatio { get; set; }//10%
        public int RepeatConsumerPeriod { get; set; }//半年,180天
        public decimal RepeatConsumerPayParent { get; set; }//重消上返金额 40元。
        public int RepeatConsumerMaxLayer { get; set; }//重消上返最大层数。
        public decimal RepeatConsumerPassFeeRatio { get; set; }//重消过路费率。

        /// <summary>
        /// 管理费，税金比率。提现时扣除。
        /// </summary>
        public decimal ManageFeeRatio { get; set; }//10%

        /// <summary>
        /// 首线满层奖层数
        /// </summary>
        public int FirstFullLayer { get; set; }//7层
        public int OtherFullLayer { get; set; }//6层
        public decimal FullLayerPride { get; set; }//30000元
        /// <summary>
        /// 参加结算的人员列表
        /// </summary>
        public string SettleCustomerIds { get; set; }
        public bool   BeSendEmailAtSettle { get; set; }
        public string BankName { get; set; }
        public string VisaCardNumber { get; set; }
        public string VisaName { get; set; }
        public string BankAddr { get; set; }
        public DateTime BeginDateTime { get; set; }
        public TimeSpan Peried { get; set; }
    }
}
