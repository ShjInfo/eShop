using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Nop.Core.Domain.Wx
{
    //	CREATE TABLE[dbo].[WxMenu]
    //	(

    //   [Id][int] IDENTITY(1,1) NOT NULL,

    //  [menu_type] [int]
    //	NOT NULL,

    //  [menu_key] [int]
    //	NOT NULL,

    //  [menu_text] [nvarchar] (50) NOT NULL,

    //   [content] [nvarchar]
    //	(max) NULL,
    //CONSTRAINT[PK_WxMenu] PRIMARY KEY CLUSTERED
    //(
    //  [Id] ASC
    //)WITH(PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON[PRIMARY]
    //) ON[PRIMARY] TEXTIMAGE_ON[PRIMARY]

    public enum WxMenuType {
       [Description("菜单节点")]
        node,
          [Description("点击类型")]
       click,//表示点击类型，
        [Description("网页类型")]
        view,//表示网页类型，
       [Description("小程序类型")]
       miniprogram,
        [Description("扫码确认类型")]
        scancode_waitmsg,
        [Description("扫码推类型")]
        scancode_push,
        [Description("系统拍照类型")]
        pic_sysphoto,
        [Description("拍照或相册发图类型")]
        pic_photo_or_album,
        [Description("微信相册类型")]
        pic_weixin,
        [Description("地理位置选择类型")]
        location_select,
        [Description("素材下发类型")]
        media_id,
        [Description("跳转图文消息类型")]
        view_limited

    }
//    CREATE TABLE[dbo].[WxMenu]
//    (

//   [Id][int] IDENTITY(1,1) NOT NULL,

//  [parentId] [int] NULL,
//	[menu_type]
//    [int]
//    NOT NULL,

//    [menu_key] [nvarchar] (50) NOT NULL,
 
//     [menu_text] [nvarchar] (50) NOT NULL,
  
//      [content] [nvarchar]
//    (max) NULL,
//   CONSTRAINT[PK_WxMenu] PRIMARY KEY CLUSTERED
// (
//     [Id] ASC
// )WITH(PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON) ON[PRIMARY]
//) ON[PRIMARY] TEXTIMAGE_ON[PRIMARY]

    public class WxMenu :BaseEntity
    {
      private ICollection<WxMenu> _childMenus;
      public  int menu_type { get; set; }
       public int? parentId { get; set; }
       public  string menu_key { get; set; }
       public string menu_text { get; set; }
       public string content { get; set; }
       public string thumb_media_Id { get; set; } 
       public string thumb_media_url { get; set; }
       public int? thumbPicId { get; set; }
      
       public string media_Id { get; set; }
        public string title { get; set; }
        public string author { get; set; }
        public string digest { get; set; }
        public bool? show_cover_pic { get; set; }
        public string content_source_url { get; set; }
        public bool? need_open_comment { get; set; }
        public bool? only_fans_can_comment { get; set; }
       public DateTime? CreatedOnUtc { get; set; }
       public WxMenuType MenuType { get { return (WxMenuType)menu_type; } set { menu_type = (int)value; } }
       public WxMenu Parent { get; set; }
        public virtual ICollection<WxMenu> ChildMenus
        {
            get { return _childMenus ?? (_childMenus = new List<WxMenu>()); }
            protected set { _childMenus = value; }
        }
    }
}
