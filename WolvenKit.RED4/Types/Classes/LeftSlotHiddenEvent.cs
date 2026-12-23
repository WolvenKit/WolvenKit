using static WolvenKit.RED4.Types.Enums;

namespace WolvenKit.RED4.Types
{
	public partial class LeftSlotHiddenEvent : redEvent
	{
		[Ordinal(0)] 
		[RED("slotIndex")] 
		public CInt32 SlotIndex
		{
			get => GetPropertyValue<CInt32>();
			set => SetPropertyValue<CInt32>(value);
		}

		public LeftSlotHiddenEvent()
		{
			PostConstruct();
		}

		partial void PostConstruct();
	}
}
