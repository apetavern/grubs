using Sandbox;
using System;
using System.Linq;

namespace Editor;

/// <summary>
/// Editor commands for testing Grubs add-ons locally before uploading them to the Workshop.
/// An add-on project whose .sbproj sets <c>Metadata.ParentPackage</c> to <c>apetavern.grubs</c> opens
/// with Grubs installed as the parent game; these commands open Grubs' main scene so Play runs the
/// real game with the add-on project's assets and scripts mounted.
/// </summary>
public static class AddonTestSceneTools
{
	/// <summary>Grubs' main scene (the <c>StartupScene</c> in the Grubs project).</summary>
	public const string ScenePath = "scenes/beach.scene";

	/// <summary>
	/// Opens the Grubs main scene in the editor, loading it from the mounted Grubs package when this is an add-on project.
	/// </summary>
	[Menu( "Editor", "Grubs/Open Add-on Test Scene", "sports_esports" )]
	public static void OpenTestScene()
	{
		var session = SceneEditorSession.All.FirstOrDefault( x =>
			string.Equals( x.Scene?.Source?.ResourcePath, ScenePath, StringComparison.OrdinalIgnoreCase ) );

		session ??= SceneEditorSession.CreateFromPath( ScenePath );

		if ( session is null )
		{
			Log.Error( $"Could not open the Grubs test scene '{ScenePath}'. Make sure this project targets Grubs (Metadata.ParentPackage = \"apetavern.grubs\") and the Grubs package is installed." );
			return;
		}

		session.MakeActive();

		if ( string.Equals( Project.Current?.Config?.Type, "addon", StringComparison.OrdinalIgnoreCase ) )
		{
			Log.Info( "Grubs add-on test scene open. Press Play to run Grubs with this project's assets mounted; your local add-on is included by default in Lobby → Add-ons." );
		}
	}

	/// <summary>
	/// Opens the Grubs main scene and immediately starts playing it.
	/// </summary>
	[Menu( "Editor", "Grubs/Play Add-on Test Scene", "play_arrow" )]
	public static void PlayTestScene()
	{
		OpenTestScene();

		if ( !Game.IsPlaying && SceneEditorSession.Active is not null )
			EditorScene.Play();
	}
}
