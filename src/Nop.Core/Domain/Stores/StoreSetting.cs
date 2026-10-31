
using System;
using System.Collections.Generic;
using Nop.Core.Configuration;

namespace Nop.Core.Domain.Stores
{
   public  class StoreSetting : ISettings
    {
       public void WriteToFile(string fileName)
       {
           var writer = new System.Xml.Serialization.XmlSerializer(this.GetType());
           var file = new System.IO.StreamWriter(fileName);
           writer.Serialize(file, this);
           file.Close();

       }

       public static StoreSetting ReaderFromFile(string fileName)
       {
           var reader = new System.Xml.Serialization.XmlSerializer(typeof(StoreSetting));

           // Read the XML file.
           var file = new System.IO.StreamReader(fileName);

           // Deserialize the content of the file into a Book object.
           return (StoreSetting)reader.Deserialize(file);
       }

       public static List<string> RankName(StoreSetting setting)
       {
           var list = new List<string>();
           list.AddRange(setting.RankNames.Split(','));
           
           return list;
       }
           public string     ShopName { get; set; }
       public string DefaultTitle { get; set; }
       public string     ShopUrl { get; set; }
           public bool       SslEnabled { get; set; }
            public string    Hosts { get; set; }
             public string   ShopPhone { get; set; }
             public string   ShopQq { get; set; }
             public string   ShopWw { get; set; }
            public string    PosName { get; set; }
             public double   PosLatitude { get; set; }
            public double    PosLongitude { get; set; }
            public string    OwnerUsername { get; set; }
            public string OwnerEmail { get; set; }
       public string OwnerBankName { get; set; }
       public string OwnerVisaCardNumber { get; set; }
       public string OwnerBankAddr { get; set; }
       public string OwnerVisaName { get; set; }
       public string PayingTimeSpan { get; set; }
       public string OwnerPassWord { get; set; }
       public string PrivateKey { get; set; }//非对称加密私码
       public string PublicKey { get; set; }//非对称加密公码
       public string StoreKey { get; set; }
       public string IcoName { get; set; }//公司图标文件名称
       public string LogoName { get; set; }//公司logo
       public bool PreProductBuyingSuits { get; set; }//推荐人须买产品
       public bool BeginWithLogin { get; set; }//开始为登录界面
       public bool FreeRegister { get; set; }//自由注册

       public bool BeCargoAddressEnable { get; set; }//会员注册显示货物地址
       public bool BeRegisterAddressEnable { get; set; }//会员注册需要注册区域
       public bool BeRegisterCenterEnable { get; set; }//报单中心报单
       public bool BeCustomerIdCardNumberEnable { get; set; }//需要身份证编号
       public bool BeRegisterRankEnable { get; set; }//会员注册显示报单级别
       public string RankNames { get; set; }
       public bool AllowCustomersToSetTimeZone { get; set; }
       public string DefaultStoreTimeZoneId { get; set; }
       public bool GenderEnabled { get; set; }
       public bool DateOfBirthEnabled { get; set; }
       public bool DisplayCaptcha { get; set; }
       public bool RegisterBankEnabled { get; set; }
       /// <summary>
       /// Gets or sets a value indicating whether 'Newsletter' form field is enabled
       /// </summary>
       public bool NewsletterEnabled { get; set; }
       /// <summary>
       /// Gets or sets a value indicating whether usernames are used instead of emails
       /// </summary>
       public bool UsernamesEnabled { get; set; }
       public bool CompanyEnabled { get; set; }
       public bool PhoneEnabled { get; set; }

       public bool SupportAliBuy { get; set; }//支持支付宝结算
       public string AliPid { get; set; }//合作者身份PID
       public string AliKey { get; set; }//密码
       public string AliWebKey { get; set; }//手机密码
       public bool DisplayProductPictures { get; set; }
    }
}
