using System.ComponentModel;

namespace Nop.Core.Domain.Shipping
{
    /// <summary>
    /// Represents the shipping status enumeration
    /// </summary>
    public enum ShippingStatus : int
    {
        [Description("未定义")]
        Undefine,
        /// <summary>
        /// Shipping not required
        /// </summary>
        [Description("无需邮送")]
        ShippingNotRequired = 10,
        /// <summary>
        /// Not yet shipped
        /// </summary>
        [Description("未邮送")]
        NotYetShipped = 20,
        /// <summary>
        /// Partially shipped
        /// </summary>
        [Description("部分已邮送")]
        PartiallyShipped = 25,
        /// <summary>
        /// Shipped
        /// </summary>
        [Description("已邮送")]
        Shipped = 30,
        /// <summary>
        /// Delivered
        /// </summary>
        [Description("已送达")]
        Delivered = 40,

        [Description("拒收")]
        Refused = 50,

        [Description("申请换货")]
        AskReTurn =60,

        [Description("已换货")]
        ReTurned =70
    }
}
