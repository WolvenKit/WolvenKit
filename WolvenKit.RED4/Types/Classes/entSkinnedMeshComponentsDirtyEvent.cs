
namespace WolvenKit.RED4.Types
{
	public abstract partial class entSkinnedMeshComponentsDirtyEvent : redEvent
	{
		public entSkinnedMeshComponentsDirtyEvent()
		{
			PostConstruct();
		}

		partial void PostConstruct();
	}
}
