# Changelog

All notable changes to this project will be documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).



## [3.9.1] - 2026-12-25

### Fixed

- The progress bar in the **Metadata Importer** window no longer jumps back to 0% while the operation status shows **Processing...**: the buffered progress report of a background job carries an empty message and a zero value before its first update, and such a report now only updates the status message, keeping the progress bar at its current value.



## [3.9.0] - 2026-12-25

### Changed

- The heavy Unity-free build work (Excel workbook parsing, entity data conversion and database writing) now runs on background threads; the main thread coroutine only polls the buffered progress each frame, so the build is no longer throttled by the editor frame rate and the editor stays responsive even when it is unfocused.
- The settings-derived values (encryption/compression flags and the provider instances) are captured on the main thread before the background threads start, so the background threads never touch the ScriptableObject settings.
- **MetadataAssetUtility** has been split into a partial class: the background threading part (the build coroutine, the background job runner, the per-entity generation and the database wrapping) has been moved into the new **MetadataAssetUtility.Tasks.cs** script, leaving the Excel parsing, the script generation and the byte utilities in the main script.



## [3.8.7] - 2026-12-25

### Changed

- The entity script property generation has been redesigned from a caching factory with editor classes to a single static dispatcher: **PropertyStringEditors** maps property types to edit functions by structural rules (enum, Unity types and Unity type arrays), so a new Unity type is handled automatically once it is registered in **PropertyTypeNames**; the caching factory **PropertyStringEditorFactory** and its editor classes are removed.
- The enum property name, the enum type name, the Unity value property type name, the Unity property name and the Unity type constructor parameter count are now read through typed `EntityPropertyRawInfo` accessors instead of magic parameter indexes.
- The temporary string allocations during entity script generation are reduced by appending the constructor arguments and the array getter body directly into the string builders instead of building per-parameter interpolated strings.
- The property raw info creation has been redesigned from a caching factory with editor classes to a single static dispatcher: **PropertyRawInfoEditors** maps property types to edit functions by structural rules (enum, Unity types and Unity type arrays) with the Unity type descriptors collapsed into a data table, so a new Unity type is handled automatically once it is registered in **PropertyTypeNames**; the caching factory **PropertyRawInfoEditorFactory** and its editor classes are removed.
- The raw info of the enum property and the Unity-typed property is now created through the named `EntityPropertyRawInfo.CreateEnum`/`CreateUnityValue` factories, which derive the `Value`-suffixed property names and fill the parameters internally, eliminating the magic parameter indexes on the producing side and the per-column parameter array boxing.
- The enum value collection is optimized from quadratic to linear: the in-worksheet dedup and the cross-worksheet merge in `AppendEnumValuesFromOtherWorksheets` now use a `HashSet` instead of a linear list scan, and the intermediate array-to-list round trip is removed.



## [3.8.6] - 2026-12-25

### Changed

- The metadata build performance is improved to be closer to the command line generator: progress reporting repaints only the **Metadata Importer** window instead of all editor views, and the redundant scene view repaints are removed.
- The entity scripts and database files written during building are imported together by a single **AssetDatabase.Refresh** at the end of each build step, instead of a per-file **AssetDatabase.ImportAsset** call with **ImportAssetOptions.ForceUpdate**.
- The unchanged metadata entities in an incremental build now only parse the structure rows, skipping the full data parsing and the dynamic entity type creation of clean entities.
- The per-row reflection calls are eliminated: the database insert, the entity constructor and the entity property setters are compiled once by expression trees and cached per entity type, so writing data rows is a direct delegate invocation with zero boxing.



## [3.8.5] - 2026-12-25

### Added

- The **Build success!** status message now shows the total build time, measured from clicking the build button until the message is displayed; it is shown in milliseconds when under one second, otherwise in seconds, including minutes for durations over a minute and hours for durations over an hour.



### Changed

- The property type conversion pipeline has been redesigned from converter classes to a static delegate registry: **PropertyTypeConverterFactory** now maps every property type name directly to a parse delegate provided by **PropertyTypeParsers**, all 47 converter classes are collapsed into a few generic combinators (built-in arrays, Unity values and Unity arrays), and the enum value names are read through the typed `EntityPropertyRawInfo.EnumValues` accessor instead of a magic parameter index; adding a new property type now only requires one registry entry.
- Number cell parsing no longer uses uncached reflection (`GetMethod` + `MethodBase.Invoke`) for every value; the `TryParse` delegate of each numeric type is compiled once into a cached delegate, making the parse path a direct delegate invocation (about 25x faster in benchmarks); the boolean parser no longer applies a redundant title-case conversion.
- Number parsing styles are tightened from `NumberStyles.Any` to `Integer` for integer types, `Float | AllowThousands` for `float`/`double` and `Number` for `decimal`; values such as hexadecimal-like (`1A2B`) or grouped integers (`1,000`) no longer parse into integer cells and fall back to zero.



## [3.8.3] - 2026-12-25

### Changed

- The inline progress display now also reports progress while writing entity data into the database files, showing the writing row count per entity instead of staying static; progress is throttled to update only when the overall percentage changes to avoid unnecessary window repaints.



## [3.8.1] - 2026-12-24

### Fixed

- Fixed the **Remove Redundant Files** feature failing to delete redundant entity scripts and database files when the Excel workbook snapshot was out of sync with the disk; redundant files are now detected by scanning existing entity scripts and database files against the remaining Excel workbooks, and the importer continues script compilation and database generation after removal.
- Fixed exceptions when the Excel workbook files folder is missing, and downgraded the "No excel files found" message to a warning.



## [3.8.0] - 2026-12-24

### Changed

- Replaced the modal progress bar and dialog popups in the metadata importer tool with inline operation status and progress display inside the **Metadata Importer** window.



## [3.7.3] - 2026-12-24

### Changed

- Extracted the Reflection.Emit dynamic metadata entity type generation into **MetadataEntityTypeFactory**, shared by **MetadataDatabaseFileGenerator** and the Unity editor importer; database files are now generated immediately without waiting for entity scripts to be compiled and the domain reloaded.



### Fixed

- Fixed metadata database files changing on every full build (with or without encryption): the random creator GUID in the iBoxDB file header is normalized to a deterministic GUID, the encryption key and IV are derived deterministically, and unchanged database files are no longer rewritten or reimported.
- Fixed potential trailing buffer padding in database files caused by using `MemoryStream.GetBuffer()` instead of `MemoryStream.ToArray()`.



## [3.7.2] - 2026-12-23

### Changed

- Dependency package **io.github.idreamsofgame.resharp.data.iboxdb** has been upgraded to **3.1.0**.



### Fixed

- Fixed incremental build occasionally missing new data because the database generation callback ran in the old AppDomain with stale entity types; entity script generation now detects unchanged scripts, and pending builds continue after domain reload via `[DidReloadScripts]`.



## [3.7.1] - 2026-12-02

### Fixed

- Fixed bug if entity scripts have no change and compilation finished will not continue to generate datatbase files.



## [3.7.0] - 2026-11-24

### Added

- Merges multiple Excel workbook files into one database file when their names share the prefix before a hyphen '-', the database file is named by that prefix.



## [3.6.0] - 2026-11-24

### Added

- Supports multiple sheets data importing.
- Merges multiple Excel workbook files into one database file when their names share the prefix before a hyphen '-', the database file is named by that prefix.
- Ignores empty worksheets and worksheets whose name starts with `##`.



## [3.5.3] - 2026-11-11

### Changed

- Call method **CompilationPipeline.RequestScriptCompilation** after metadata entity scripts generated.



## [3.5.2] - 2026-11-09

### Changed

- Dependency package **io.github.idreamsofgame.unisharper.core** has been upgraded to **2.0.9**.



## [3.5.1] - 2026-10-28

### Added

- Adds class **MetadataDatabaseFileGenerator** to generate meta database files without Unity Editor GUI.



### Changed

- Updates the **README.md**.



## [3.4.0] - 2026-10-27

### Added

- Adds new implementation of interface **IDatabaseCompressionProvider**: **LZ4CompressionProvider**.



### Changed

- Updates the version of package dependency: **io.github.idreamsofgame.unisharper.core**.



## [3.3.5] - 2026-08-31

### Changed

- Changed the method for retrieving the modified time of **.xlsx** files.



## [3.3.1] - 2026-08-27

### Changed

- Improves metadata assets incremental build performance.



## [3.3.0] - 2026-08-26

### Changed
- Replaced the previously used Excel workbook file SHA256 hash value with Excel workbook file metadata Length and LastWriteTimestamp for file change detection.




## [3.2.2] - 2026-06-11

### Fixed

- Fixed error of manages code stripping.



## [3.2.0] - 2026-06-09

### Changed

- Removes prefix "Unity" of assembly definition files.



## [3.1.2] - 2026-05-14

### Added

- Adds method **FindEntities** to class **MetadataManager**.



## [3.1.1] - 2026-05-14

### Added

- Adds method **GetEntities** to class **MetadataManager**.



## [3.1.0] - 2026-05-14

### Added

- Adds methods **Count** and **CountByQuery** to class **MetadataManager**.



### Changed

- The **io.github.idreamsofgame.resharp.data.iboxdb** package has been updated to **3.0.0**.
- Rename some methods of class **MetadataManager**.
- Refactor class **MetadataManager**.



## [3.0.0] - 2026-04-29

### Added

- Adds interface **IDatabaseCryptoProvider**.
- Adds interface **IDatabaseCompressionProvider**.
- Supports database encryption and compression.
- Supports custom database crypto provider and compression provider.



## [2.6.0] - 2026-04-02

### Changed

- Updates the version of dependency **io.github.idreamsofgame.unisharper.core**.



## [2.5.15] - 2025-08-12

### Fixed

- Fixed long file name of excel cause build metadata failed.



### Changed

- The settings file **MetadataAssetSettings** can be placed anywhere in project.



## [2.5.12] - 2024-07-02

### Fixed

- Fixed compilation errors in Unity 2019.4.



## [2.5.4] - 2023-12-12

### Fixed

- Fixed invalid property name or type cause metadata generation incorrect.



## [2.5.0] - 2023-11-24

### Added

- **Metadata Persistent Store Path** supports package path, e.g. **Packages/com.xxx.xxx**.
- **Entity Scripts Store Path** supports package path, e.g. **Packages/com.xxx.xxx**.



## [2.3.0] - 2022-12-26

### Added

- Surport UnityEngine type array parsing: **Vector2[]**/**Vector2Int[]**/**Vector3[]**/**Vector3Int[]**/**Vector4[]**/**RangeInt[]**/**Quaternion[]**/**Rect[]**/**RectInt[]**/**Color[]**/**Color32[]**.



## [2.2.0] - 2022-12-10

### Added

- Surport UnityEngine types parsing: **Vector2**/**Vector2Int**/**Vector3**/**Vector3Int**/**Vector4**/**RangeInt**/**Quaternion**/**Rect**/**RectInt**/**Color**/**Color32**.



## [2.1.0] - 2022-11-08

### Added

- Cache MD5 of excel files to determine whether update metadata database file in Project or not.
- Adds **Delete Redundant Metadata?** option to determine whether delete redundant metadata database files and entity scripts or not.



### Changed

- Refactor GUI layout of importer window.



## [2.0.0] - 2021-06-29

### Changed

- Change code to adjust iBoxDB version 3.5.



## [1.1.0] - 2020-04-24

### Added

- Add setting data encryption/decryption to protect database file.

  

## [1.0.0] - 2020-04-24

### Added

- Initial unity project.
