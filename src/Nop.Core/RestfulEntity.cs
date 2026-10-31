using System;
using System.Web.Mvc;

namespace Nop.Core
{
    public abstract class RestfulEntity:BaseEntity
    {
        public virtual void BindModel(ControllerContext controllerContext, ModelBindingContext bindingContext)
        {
            //判断，如果存在一个model则更新，否则创建
            RestfulEntity model = (RestfulEntity)bindingContext.Model ?? (RestfulEntity)DependencyResolver.Current.GetService(typeof(RestfulEntity));

            //检查下这个Value Provider是否具有必须的前缀
            bool hasPrefix = bindingContext.ValueProvider.ContainsPrefix(bindingContext.ModelName);
            string searchPrefix = (hasPrefix) ? bindingContext.ModelName + "." : "";

            //填充model对象的字段
            model.Id = int.Parse(GetValue(bindingContext, searchPrefix, "Id"));
            model.TimeStamp = DateTime.Parse(GetValue(bindingContext, searchPrefix, "TimeStamp"));
            
        }
        private string GetValue(ModelBindingContext context, string prefix, string key)
        {
            ValueProviderResult vpr = context.ValueProvider.GetValue(prefix + key);
            return vpr == null ? null : vpr.AttemptedValue;
        }

       
        public DateTime TimeStamp { get; set; }
    }
    
}
