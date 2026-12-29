using static WolvenKit.RED4.Types.Enums;

namespace WolvenKit.RED4.Types
{
	public partial class gameuiSaveHandlingController : gameuiMenuGameController
	{
		[Ordinal(3)] 
		[RED("NeedToDisplayLoadMenuUpdateModsPopup")] 
		public gameuiLoadUISendModInfoToUpdateCallback NeedToDisplayLoadMenuUpdateModsPopup
		{
			get => GetPropertyValue<gameuiLoadUISendModInfoToUpdateCallback>();
			set => SetPropertyValue<gameuiLoadUISendModInfoToUpdateCallback>(value);
		}

		[Ordinal(4)] 
		[RED("ModVerifLoadingPopupBegin")] 
		public inkEmptyCallback ModVerifLoadingPopupBegin
		{
			get => GetPropertyValue<inkEmptyCallback>();
			set => SetPropertyValue<inkEmptyCallback>(value);
		}

		[Ordinal(5)] 
		[RED("ModVerifPopupEnd")] 
		public inkEmptyCallback ModVerifPopupEnd
		{
			get => GetPropertyValue<inkEmptyCallback>();
			set => SetPropertyValue<inkEmptyCallback>(value);
		}

		public gameuiSaveHandlingController()
		{
			NeedToDisplayLoadMenuUpdateModsPopup = new gameuiLoadUISendModInfoToUpdateCallback { CallbackName = "OnNeedToDisplayLoadMenuUpdateModsPopup" };
			ModVerifLoadingPopupBegin = new inkEmptyCallback { CallbackName = "OnModVerifLoadingPopupBegin" };
			ModVerifPopupEnd = new inkEmptyCallback { CallbackName = "OnModVerifPopupEnd" };

			PostConstruct();
		}

		partial void PostConstruct();
	}
}
