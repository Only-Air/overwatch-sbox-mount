using System;

namespace OwMount;

/// <summary>
/// Where converted content comes from. Inside an addon the files sit next to it (mounted); inside a
/// mount package they are written into the s&amp;box data folder by our converter and read from there.
/// Neither may use System.IO: it is a prohibited API in shipped code.
///
/// Both file systems can be null while the mount is initialising (the mount host registers the type
/// before the data folder and the mounted project exist), so every access is null checked.
/// </summary>
public static class OwContent
{
	/// <summary>Root inside the data folder that the converter writes to.</summary>
	public const string DataRoot = "overwatch";

	public static bool Exists( string path )
	{
		var data = FileSystem.Data;
		if ( data is not null && data.FileExists( DataPath( path ) ) ) return true;
		var mounted = FileSystem.Mounted;
		if ( mounted is null ) return false;
		return mounted.FileExists( path ) || mounted.FileExists( DataPath( path ) );
	}

	public static string ReadText( string path )
	{
		var data = FileSystem.Data;
		if ( data is not null && data.FileExists( DataPath( path ) ) ) return data.ReadAllText( DataPath( path ) );
		var mounted = FileSystem.Mounted;
		if ( mounted is not null && mounted.FileExists( DataPath( path ) ) ) return mounted.ReadAllText( DataPath( path ) );
		if ( mounted is not null ) return mounted.ReadAllText( path );
		throw new Exception( $"content {path} is not available yet" );
	}

	public static byte[] ReadBytes( string path )
	{
		var data = FileSystem.Data;
		if ( data is not null && data.FileExists( DataPath( path ) ) ) return data.ReadAllBytes( DataPath( path ) ).ToArray();
		var mounted = FileSystem.Mounted;
		if ( mounted is not null && mounted.FileExists( DataPath( path ) ) ) return mounted.ReadAllBytes( DataPath( path ) ).ToArray();
		if ( mounted is not null ) return mounted.ReadAllBytes( path ).ToArray();
		throw new Exception( $"content {path} is not available yet" );
	}

	public static string Resolve( string path ) => Exists( DataPath( path ) ) ? DataPath( path ) : path;

	static string DataPath( string path ) => path.StartsWith( DataRoot + "/" ) ? path : DataRoot + "/" + path.TrimStart( '/' );
}

