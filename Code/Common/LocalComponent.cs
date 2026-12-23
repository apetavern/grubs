namespace Grubs.Common;

/// <summary>
/// A wrapper for components to store a local reference to that component.
/// Set the static Local property to this instance in OnStart. Do not forget an IsProxy check!
/// </summary>
/// <typeparam name="T">The component type to keep a local instance of.</typeparam>
public abstract class LocalComponent<T> : Component, IHotloadManaged where T : LocalComponent<T>
{
	private static T _local;
	
	protected virtual bool CanBeLocal => true;

	public static T Local
	{
		get
		{
			if ( _local is null || !_local.IsValid() )
			{
				return Game.ActiveScene?.GetAllComponents<T>().FirstOrDefault( c => (c.Network.IsOwner || !c.IsProxy) && c.CanBeLocal );
			}
			return _local;
		}
		protected set
		{
			_local = value;
		}
	}
	
	void IHotloadManaged.Destroyed( Dictionary<string, object> state )
	{
		state["IsActive"] = _local == this;
	}

	void IHotloadManaged.Created( IReadOnlyDictionary<string, object> state )
	{
		if ( state.GetValueOrDefault( "IsActive" ) is true )
		{
			Local = (T)this;
		}
	}

	protected override void OnDestroy()
	{
		base.OnDestroy();

		if ( _local == this )
			Local = null;
	}
}
