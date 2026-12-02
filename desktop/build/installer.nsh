; Additions to the OpenVP installer (electron-builder's assisted NSIS installer, see "nsis" in package.json).
;
; Start with Windows: the finish page has a "Start OpenVP when Windows starts" box, unticked by default. Ticked,
; it adds OpenVP to the current user's Run key under the name "OpenVP", the same entry the app's
; Settings > Start OpenVP when Windows starts menu item turns on and off. Silent installs (the app updating
; itself) don't show the finish page, so an update leaves the setting as it was.
; The uninstaller removes the entry, except when it runs as part of an update.

!macro customFinishPage
  Function StartApp
    ${if} ${isUpdated}
      StrCpy $1 "--updated"
    ${else}
      StrCpy $1 ""
    ${endif}
    ${StdUtils.ExecShellAsUser} $0 "$launchLink" "open" "$1"
  FunctionEnd

  Function StartWithWindows
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "OpenVP" '"$INSTDIR\${APP_EXECUTABLE_FILENAME}"'
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run" "OpenVP"
  FunctionEnd

  !define MUI_FINISHPAGE_RUN
  !define MUI_FINISHPAGE_RUN_FUNCTION "StartApp"
  !define MUI_FINISHPAGE_SHOWREADME
  !define MUI_FINISHPAGE_SHOWREADME_TEXT "Start OpenVP when Windows starts"
  !define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED
  !define MUI_FINISHPAGE_SHOWREADME_FUNCTION "StartWithWindows"
  !insertmacro MUI_PAGE_FINISH
!macroend

!macro customUnInstall
  ${ifNot} ${isUpdated}
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "OpenVP"
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run" "OpenVP"
  ${endIf}
!macroend
