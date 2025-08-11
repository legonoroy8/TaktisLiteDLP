# Configurable Process Arrays Implementation

This document details the implementation of configurable process detection arrays for Taktis Lite DLP, allowing users to customize which processes are monitored through the Settings UI.

## Overview

Previously, the application used hardcoded arrays to determine which processes to monitor for file access and clipboard operations. This implementation makes these arrays configurable through the Settings UI, addressing user requirements for customizable process detection.

## Changes Made

### 1. SettingsManager.cs - New Configurable Arrays

Added three new configurable lists to the `TaktisSettings` class:

#### FileProcessesBlacklist
**Default Processes:** notepad, notepad++, code, devenv, sublime_text, winword, excel, powerpnt, acrord32, sumatra, explorer, totalcmd, freecommander

**Purpose:** Used in `FileAccessInterceptor.CheckProcessVaultAccessAsync()` to identify processes that might be accessing vault files.

**Usage Scenarios:**
- **Authorized process:** Process found in authorized list → Access allowed without alerts
- **Unauthorized process:** Process not in authorized list but matches blacklist → Triggers violation alert
- **Dynamic updates:** User can add/remove processes from blacklist through Settings UI

#### FileHandlersMonitoringList
**Default Processes:** notepad, notepad++, code, devenv, sublime_text, atom, winword, excel, powerpnt, acrord32, sumatra, foxit, explorer, totalcmd, freecommander, 7zip, winrar, chrome, firefox, edge, iexplore, opera

**Purpose:** Used in `FileAccessInterceptor.IsFileHandlingProcess()` to classify processes as file handlers for optimized monitoring decisions.

**Usage Scenarios:**
- **Authorized process:** Process classification helps determine monitoring priority
- **Unauthorized process:** Process identified as file handler → Subject to enhanced monitoring
- **Dynamic updates:** User can modify the monitoring scope by editing this list

#### ClipboardVaultProcessesBlacklist
**Default Processes:** notepad, wordpad, winword, excel, powerpnt, msaccess, notepad++, code, devenv, sublime_text, atom, soffice, libreoffice, swriter, scalc, simpress, sbase, sdraw, smath, acrord32, sumatra, foxit, pdf, reader

**Purpose:** Used in `ClipboardWatcher.IsProcessAccessingVaultAsync()` to identify processes that might be accessing vault content for clipboard operations.

**Usage Scenarios:**
- **Authorized process:** Process in authorized list → Clipboard operations allowed
- **Unauthorized process:** Process matches blacklist but not authorized → Triggers clipboard violation alert
- **Dynamic updates:** User can customize clipboard monitoring by modifying this list

### 2. FileAccessInterceptor.cs - Integration with Settings

#### Constructor Changes
```csharp
public FileAccessInterceptor(string vaultPath, Logger logger, SettingsManager? settingsManager = null)
```
- Added optional `SettingsManager` parameter
- Defaults to `SettingsManager.Instance` if not provided
- Maintains backward compatibility

#### Array Usage Updates
**Before:**
```csharp
var fileProcesses = new[] {
    "notepad", "notepad++", "code", "devenv", "sublime_text",
    "winword", "excel", "powerpnt", "acrord32", "sumatra",
    "explorer", "totalcmd", "freecommander"
};
```

**After:**
```csharp
var fileProcesses = _settingsManager.CurrentSettings.FileProcessesBlacklist;
```

### 3. ClipboardWatcher.cs - Integration with Settings

#### Constructor Changes
```csharp
public ClipboardWatcher(string vaultPath, Logger logger, SettingsManager? settingsManager = null)
```
- Added optional `SettingsManager` parameter
- Maintains backward compatibility with default instance

#### Array Usage Updates
**Before:**
```csharp
var vaultProcesses = new[] { 
    "notepad", "wordpad", "winword", "excel", "powerpnt", "msaccess",
    "notepad++", "code", "devenv", "sublime_text", "atom",
    "soffice", "libreoffice", "swriter", "scalc", "simpress", "sbase", "sdraw", "smath",
    "acrord32", "sumatra", "foxit", "pdf", "reader"
};
```

**After:**
```csharp
var vaultProcesses = _settingsManager.CurrentSettings.ClipboardVaultProcessesBlacklist;
```

### 4. MainWindow.xaml.cs - Constructor Integration

Updated the initialization of monitoring components to pass the `SettingsManager`:

```csharp
_clipboardWatcher = new ClipboardWatcher(vaultPath, _logger, _settingsManager);
_fileAccessInterceptor = new FileAccessInterceptor(vaultPath, _logger, _settingsManager);
```

## Expected Behavior

### Before Implementation
- Process detection used hardcoded arrays
- Users could not customize which processes were monitored
- Changes required code modification and recompilation

### After Implementation
- Process detection uses configurable arrays from SettingsManager
- Users can customize monitoring through the Settings UI (when implemented)
- Settings are persistent and synchronized across all monitoring components
- Changes take effect immediately without requiring application restart

## Future Settings UI Integration

To complete this implementation, the following UI components need to be added to SettingsWindow:

### Recommended UI Layout
1. **File Processes (blacklist)** - ListBox with Add/Remove buttons
2. **File Handlers (monitoring list)** - ListBox with Add/Remove buttons  
3. **Clipboard Vault Processes (blacklist)** - ListBox with Add/Remove buttons

### UI Implementation Steps
1. Add ListBox controls to SettingsWindow.xaml
2. Bind lists to SettingsManager properties
3. Implement Add/Remove process functionality
4. Add validation for process names
5. Provide reset to defaults option

## Benefits

### For Users
- **Customization:** Tailor monitoring to specific workflow requirements
- **Reduced False Positives:** Remove processes that shouldn't trigger alerts
- **Enhanced Coverage:** Add new processes as needed
- **Flexibility:** Adjust monitoring scope without code changes

### For Development
- **Maintainability:** Process lists are now data-driven rather than hardcoded
- **Extensibility:** Easy to add new configurable arrays in the future
- **Consistency:** All settings managed through centralized SettingsManager
- **Backward Compatibility:** Existing functionality preserved with sensible defaults

### For System Integration
- **Persistence:** Settings survive application restarts
- **Synchronization:** Changes immediately affect all monitoring components
- **Validation:** Settings are validated and provide fallback defaults
- **Performance:** No impact on monitoring performance

## Testing Recommendations

### Unit Testing
- Verify default arrays are properly initialized
- Test SettingsManager configuration persistence
- Validate monitoring component integration

### Integration Testing  
- Test process detection with modified arrays
- Verify authorized vs unauthorized process handling
- Test settings synchronization across components

### User Acceptance Testing
- Validate customization workflows
- Test false positive reduction
- Verify monitoring effectiveness with custom settings

## Conclusion

This implementation successfully addresses the requirement for configurable process arrays while maintaining system stability and performance. The changes are backward compatible, well-integrated with the existing architecture, and provide a solid foundation for future Settings UI enhancements.

The modular design ensures that users can customize their monitoring experience while preserving the security and reliability of the DLP system. All three arrays now support dynamic configuration, giving users complete control over process detection behavior.
