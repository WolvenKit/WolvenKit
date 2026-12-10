using static WolvenKit.RED4.Types.Enums;

namespace WolvenKit.RED4.Types
{
	public partial class PauseMenuGameController : gameuiMenuItemListGameController
	{
		[Ordinal(10)] 
		[RED("baseLogoContainer")] 
		public inkCompoundWidgetReference BaseLogoContainer
		{
			get => GetPropertyValue<inkCompoundWidgetReference>();
			set => SetPropertyValue<inkCompoundWidgetReference>(value);
		}

		[Ordinal(11)] 
		[RED("ep1LogoContainer")] 
		public inkCompoundWidgetReference Ep1LogoContainer
		{
			get => GetPropertyValue<inkCompoundWidgetReference>();
			set => SetPropertyValue<inkCompoundWidgetReference>(value);
		}

		[Ordinal(12)] 
		[RED("buttonHintsManagerRef")] 
		public inkWidgetReference ButtonHintsManagerRef
		{
			get => GetPropertyValue<inkWidgetReference>();
			set => SetPropertyValue<inkWidgetReference>(value);
		}

		[Ordinal(13)] 
		[RED("expansionNotyficationRef")] 
		public inkWidgetReference ExpansionNotyficationRef
		{
			get => GetPropertyValue<inkWidgetReference>();
			set => SetPropertyValue<inkWidgetReference>(value);
		}

		[Ordinal(14)] 
		[RED("emporiumFeaturesBtn")] 
		public inkCompoundWidgetReference EmporiumFeaturesBtn
		{
			get => GetPropertyValue<inkCompoundWidgetReference>();
			set => SetPropertyValue<inkCompoundWidgetReference>(value);
		}

		[Ordinal(15)] 
		[RED("gogButtonWidgetRef")] 
		public inkWidgetReference GogButtonWidgetRef
		{
			get => GetPropertyValue<inkWidgetReference>();
			set => SetPropertyValue<inkWidgetReference>(value);
		}

		[Ordinal(16)] 
		[RED("gogContainerRef")] 
		public inkCompoundWidgetReference GogContainerRef
		{
			get => GetPropertyValue<inkCompoundWidgetReference>();
			set => SetPropertyValue<inkCompoundWidgetReference>(value);
		}

		[Ordinal(17)] 
		[RED("gogUserDisplayContainerRef")] 
		public inkWidgetReference GogUserDisplayContainerRef
		{
			get => GetPropertyValue<inkWidgetReference>();
			set => SetPropertyValue<inkWidgetReference>(value);
		}

		[Ordinal(18)] 
		[RED("gogUserDisplayContainerCopyForSizeRef")] 
		public inkWidgetReference GogUserDisplayContainerCopyForSizeRef
		{
			get => GetPropertyValue<inkWidgetReference>();
			set => SetPropertyValue<inkWidgetReference>(value);
		}

		[Ordinal(19)] 
		[RED("requestHandler")] 
		public CWeakHandle<inkISystemRequestsHandler> RequestHandler
		{
			get => GetPropertyValue<CWeakHandle<inkISystemRequestsHandler>>();
			set => SetPropertyValue<CWeakHandle<inkISystemRequestsHandler>>(value);
		}

		[Ordinal(20)] 
		[RED("onlineSystem")] 
		public CWeakHandle<gameIOnlineSystem> OnlineSystem
		{
			get => GetPropertyValue<CWeakHandle<gameIOnlineSystem>>();
			set => SetPropertyValue<CWeakHandle<gameIOnlineSystem>>(value);
		}

		[Ordinal(21)] 
		[RED("buttonHintsController")] 
		public CWeakHandle<ButtonHints> ButtonHintsController
		{
			get => GetPropertyValue<CWeakHandle<ButtonHints>>();
			set => SetPropertyValue<CWeakHandle<ButtonHints>>(value);
		}

		[Ordinal(22)] 
		[RED("gogContainerController")] 
		public CWeakHandle<GogContainerController> GogContainerController
		{
			get => GetPropertyValue<CWeakHandle<GogContainerController>>();
			set => SetPropertyValue<CWeakHandle<GogContainerController>>(value);
		}

		[Ordinal(23)] 
		[RED("gogUserDisplayController")] 
		public CWeakHandle<GogUserDisplayController> GogUserDisplayController
		{
			get => GetPropertyValue<CWeakHandle<GogUserDisplayController>>();
			set => SetPropertyValue<CWeakHandle<GogUserDisplayController>>(value);
		}

		[Ordinal(24)] 
		[RED("gogUserDisplayCopyForSizeController")] 
		public CWeakHandle<GogUserDisplayController> GogUserDisplayCopyForSizeController
		{
			get => GetPropertyValue<CWeakHandle<GogUserDisplayController>>();
			set => SetPropertyValue<CWeakHandle<GogUserDisplayController>>(value);
		}

		[Ordinal(25)] 
		[RED("gameInstance")] 
		public ScriptGameInstance GameInstance
		{
			get => GetPropertyValue<ScriptGameInstance>();
			set => SetPropertyValue<ScriptGameInstance>(value);
		}

		[Ordinal(26)] 
		[RED("savesCount")] 
		public CInt32 SavesCount
		{
			get => GetPropertyValue<CInt32>();
			set => SetPropertyValue<CInt32>(value);
		}

		[Ordinal(27)] 
		[RED("quickSaveInProgress")] 
		public CBool QuickSaveInProgress
		{
			get => GetPropertyValue<CBool>();
			set => SetPropertyValue<CBool>(value);
		}

		[Ordinal(28)] 
		[RED("setCursorOnInit")] 
		public CBool SetCursorOnInit
		{
			get => GetPropertyValue<CBool>();
			set => SetPropertyValue<CBool>(value);
		}

		[Ordinal(29)] 
		[RED("axisInputReceived")] 
		public CBool AxisInputReceived
		{
			get => GetPropertyValue<CBool>();
			set => SetPropertyValue<CBool>(value);
		}

		[Ordinal(30)] 
		[RED("dpadInputReceived")] 
		public CBool DpadInputReceived
		{
			get => GetPropertyValue<CBool>();
			set => SetPropertyValue<CBool>(value);
		}

		[Ordinal(31)] 
		[RED("modChangedNotificationToken")] 
		public CHandle<inkGameNotificationToken> ModChangedNotificationToken
		{
			get => GetPropertyValue<CHandle<inkGameNotificationToken>>();
			set => SetPropertyValue<CHandle<inkGameNotificationToken>>(value);
		}

		public PauseMenuGameController()
		{
			BaseLogoContainer = new inkCompoundWidgetReference();
			Ep1LogoContainer = new inkCompoundWidgetReference();
			ButtonHintsManagerRef = new inkWidgetReference();
			ExpansionNotyficationRef = new inkWidgetReference();
			EmporiumFeaturesBtn = new inkCompoundWidgetReference();
			GogButtonWidgetRef = new inkWidgetReference();
			GogContainerRef = new inkCompoundWidgetReference();
			GogUserDisplayContainerRef = new inkWidgetReference();
			GogUserDisplayContainerCopyForSizeRef = new inkWidgetReference();
			GameInstance = new ScriptGameInstance();

			PostConstruct();
		}

		partial void PostConstruct();
	}
}
