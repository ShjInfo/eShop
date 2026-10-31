using System.ComponentModel;

namespace Nop.Core.Domain.Orders
{
    /// <summary>
    /// Represents an order status enumeration
    /// </summary>
    public enum OrderStatus : int
    {
        [Description("未定义")]
        Undefine,
        /// <summary>
        /// Pending等待处理。
        /// </summary>
        [Description("待处理")]
        Pending = 10,
        /// <summary>
        /// Processing处理中。
        /// </summary>
        [Description("处理中")]
        Processing = 20,
        /// <summary>
        /// Complete完成
        /// </summary>
        [Description("完成")]
        Complete = 30,
        /// <summary>
        /// Complete完成
        /// </summary>
        [Description("客户确认")]
        Authorized = 50,
        /// <summary>
        /// Cancelled放弃
        /// </summary>
        [Description("放弃")]
        Cancelled = 40
    }
}
