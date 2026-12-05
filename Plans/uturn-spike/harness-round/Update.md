# Fix against base

Base: `/data/rounds/1204-1602-171d42ff/Update/base/update-scenarios-report.md`  
Fix: `/data/rounds/1204-1602-171d42ff/Update/fix/update-scenarios-report.md`

0 new, 0 gone, 3 in both.

## New with the fix

None.

## Gone with the fix

None.

## In both

- `OLD-BUILD-FILE-INCONSISTENT` unchanged: **Bug** ×1: 'Valtra N134 / Seed drill 3 m': tool.defaultSectionWidth was set to 25 on v26.7.2, whose profile file holds 25, but the sections in the same file give 12 (ActualToolWidth): the release wrote a file that disagrees with itself (seen in: U-26.7.2. Reported: v26.7.2 default section width not applied to the sections; released bundle, cannot change)
- `OLD-BUILD-SETTING-NOT-SAVED` unchanged: **Bug** ×18: 'Fendt 312 / Sprayer 8 m': vehicle.wheelbase was set to 2.7 on v26.7.1, which wrote 2.5 into the profile file: the release's own doing, nothing for this build to lose (reads back as 2.5) (seen in: U-26.7.1. Reported: v26.7.1 profile.new did not activate the new profile; released bundle, cannot change)
- `OLD-BUILD-SAVE-ERROR` unchanged: **Robustness** ×5: v26.7.1 could not write appsettings.json and left AgOpenWeb/save_error.txt: The process cannot access the file '<data folder>/AgOpenWeb/appsettings.json.tmp' because it is being used by another process. | at Microsoft.Win32.SafeHandles.SafeFileHandle.Init(String path, FileMode mode, FileAccess access, FileShare share, FileOptions options, Int64 preallocationSize, Int64& fileLength, UnixFileMode& filePermissions) | at Microsoft.Win32.SafeHandles.SafeFileHandle.Open(String fullPath, FileMode mode, FileAccess access, FileShare share, FileOptions options, Int64 preallocationSize, UnixFileMode openPermissions, Int64& fileLength, UnixFileMode& filePermissions, Boolean failForSymlink, Boolean& wasSymlink, Func`4 createOpenException) | at System.IO.Strategies.OSFileStreamStrategy..ctor(String path, FileMode mode, FileAccess access, FileShare share, FileOptions options, Int64 preallocationSize, Nullable`1 unixCreateMode) | at System.IO.FileStream..ctor(String path, FileMode mode, FileAccess access, FileShare share) (seen in: U-26.7.1, U-26.7.2, U-26.7.3, U-26.7.4, UK-26.7.4. Reported: v26.7.1 wrote appsettings.json twice at once (save_error.txt); released bundle, cannot change)
