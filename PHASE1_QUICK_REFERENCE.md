# Phase 1 Quick Reference Guide

## What Was Changed?

### 3 Files Modified:
1. **TLDLP.sidekick\TLDLP.sidekick.csproj** - Added self-contained build settings
2. **TaktisLiteDLP.csproj** - Changed post-build to publish sidekick
3. **MainWindow.xaml.cs** - Changed sidekick launch method + **TLDLP.sidekick\Program.cs** - Added power throttling disable

---

## Quick Test Commands

### Build the project:
```powershell
dotnet build "C:\Users\legon\Documents\Taktis\Client\Taktis\Apps\Taktis Lite DLP\Taktis Lite DLP Assets\TaktisLiteDLP.csproj" --configuration Release
```

### Check sidekick file size:
```powershell
Get-Item "C:\Users\legon\Documents\Taktis\Client\Taktis\Apps\Taktis Lite DLP\Taktis Lite DLP Assets\bin\Release\net6.0-windows\win-x64\TLDLP.sidekick.exe" | Select-Object Name, Length
```
**Expected:** ~10 MB (10,417,409 bytes)

### View sidekick logs:
```powershell
Get-Content "$env:LOCALAPPDATA\TLDLP\watchdog.log" -Tail 20
```

### Clear sidekick logs (for fresh test):
```powershell
Remove-Item "$env:LOCALAPPDATA\TLDLP\watchdog.log" -ErrorAction SilentlyContinue
```

---

## Testing Quick Checks

### ✅ Is sidekick running?
```powershell
Get-Process TLDLP.sidekick -ErrorAction SilentlyContinue
```

### ✅ Check sidekick priority:
```powershell
Get-Process TLDLP.sidekick | Select-Object Name, PriorityClass
```
**Expected:** PriorityClass = `AboveNormal`

### ✅ Kill main app to test restart:
```powershell
Stop-Process -Name TaktisLiteDLP -Force
Start-Sleep -Seconds 5
Get-Process TaktisLiteDLP  # Should be running again
```

### ✅ Kill sidekick to test main app restart:
```powershell
Stop-Process -Name TLDLP.sidekick -Force
Start-Sleep -Seconds 7
Get-Process TLDLP.sidekick  # Should be running again
```

---

## New Log Messages

Look for these in `%LOCALAPPDATA%\TLDLP\watchdog.log`:

```
✅ GOOD:
[2025-10-22 03:27:48] Sidekick watchdog started
[2025-10-22 03:27:48] Power throttling disabled successfully
[2025-10-22 03:27:48] Process priority set to AboveNormal

⚠️ WARNING (still works, but less optimal):
[2025-10-22 03:27:48] Warning: Could not disable power throttling
[2025-10-22 03:27:48] Failed to set process priority: Access is denied

❌ ERROR (investigate):
[2025-10-22 03:27:48] Fatal error: ...
```

---

## What's Different?

| Aspect | Before | After |
|--------|--------|-------|
| Sidekick size | ~500 KB | ~10 MB |
| .NET required | Yes (6.0+) | No (self-contained) |
| Launch method | Shell execute | Direct process |
| Can be suspended | Yes | No (throttle disabled) |
| Process priority | Normal | Above Normal |

---

## Common Issues & Fixes

### Issue: "File is in use" during build
**Fix:**
```powershell
Stop-Process -Name TaktisLiteDLP, TLDLP.sidekick -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 3
# Then rebuild
```

### Issue: Sidekick doesn't start
**Check:**
1. Does file exist?
2. Is it blocked? (Right-click → Properties → Unblock)
3. Check watchdog.log for errors

### Issue: Still getting suspended
**Verify:**
```powershell
# Check if power throttling disable worked
Get-Content "$env:LOCALAPPDATA\TLDLP\watchdog.log" | Select-String "Power throttling"
```

---

## Rollback

To quickly disable sidekick (emergency):

Edit `MainWindow.xaml.cs` line ~157:
```csharp
// StartSidekick();  // DISABLED FOR TESTING
```

Then rebuild and redeploy.

---

## Next Step: Manual Testing

1. Run the app
2. Verify sidekick starts
3. Check Task Manager for both processes
4. Try "End Task" on main app 5 times
5. Success rate should be 70-80%

**Full testing checklist:** See `PHASE1_IMPLEMENTATION_COMPLETE.md`
