using static WolvenKit.RED4.Types.Enums;

namespace WolvenKit.RED4.Types
{
	public partial class PatchFluffController : inkWidgetLogicController
	{
		[Ordinal(1)] 
		[RED("patchFluffIcon")] 
		public inkImageWidgetReference PatchFluffIcon
		{
			get => GetPropertyValue<inkImageWidgetReference>();
			set => SetPropertyValue<inkImageWidgetReference>(value);
		}

		public PatchFluffController()
		{
			PatchFluffIcon = new inkImageWidgetReference();

			PostConstruct();
		}

		partial void PostConstruct();
	}
}
