$users = [Microsoft.Win32.Registry]::Users;
foreach( $sid in $users.GetSubKeyNames() ) {
	$path = "$sid\Software\Policies\Microsoft\Windows\Explorer";
	$key = $users.OpenSubKey( $path, $true );
	if( $null -ne $key ) {
		try {
			if( $null -ne $key.GetValue( 'LockedStartLayout' ) ) {
				$key.SetValue( 'LockedStartLayout', 0, [Microsoft.Win32.RegistryValueKind]::DWord );
			}
		} finally {
			$key.Dispose();
		}
	}
}
