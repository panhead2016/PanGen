# Stops the behind-the-scenes processes only: the local backend (8765) and
# ComfyUI (8188). Close the PanGen window itself first if it is
# open - without its backend it cannot generate anything. Models, output
# and app-data (history, saved prompts, batch queue) are untouched.
foreach ($Port in @(8765, 8188)) {
    Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty OwningProcess -Unique |
        ForEach-Object {
            Write-Host "Stopping process $_ on port $Port"
            Stop-Process -Id $_ -Force -ErrorAction SilentlyContinue
        }
}
Write-Host "PanGen backend and ComfyUI stopped. VRAM should be free now."
Read-Host "Press Enter to close"
