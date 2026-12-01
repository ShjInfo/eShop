using eShop.ClientApp.Models.User;
using eShop.Community;

namespace eShop.ClientApp.ViewModels;

public partial class ProfileViewModel
{
    private string _communityProfileUser;
    private bool _communityIsCaptain;
    private bool HasCommunityAppointment=>!IsLoadingIdentity&&!User.IsGuestIdentity&&!string.IsNullOrWhiteSpace(User.UserId)&&
        User.UserId==_communityProfileUser&&_communityIsCaptain;
    internal void ApplyCommunityProfile(string userId,CommunityAccess role)
    {
        _communityProfileUser=userId;_communityIsCaptain=role.Captain;NotifyCommunityProfile();
    }
    internal void ClearCommunityProfile()
    {_communityProfileUser=null;_communityIsCaptain=false;NotifyCommunityProfile();}
    private void NotifyCommunityProfile()
    {OnPropertyChanged(nameof(PlatformRole));}
    partial void OnUserChanged(UserInfo value)
    {
        if(value.UserId!=_communityProfileUser||value.IsGuestIdentity)ClearCommunityProfile();
        else NotifyCommunityProfile();
    }
    partial void OnIsLoadingIdentityChanged(bool value)=>NotifyCommunityProfile();
}
