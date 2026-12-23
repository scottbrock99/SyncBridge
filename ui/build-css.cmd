@echo off
rem Rebuilds src\SyncBridge\wwwroot\app.css after changing the page's HTML/JS classes or ui\input.css.
rem Needs Node.js. The built app.css is already included, so you only need this when editing the interface.
cd /d "%~dp0"
if not exist node_modules call npm install
call npx @tailwindcss/cli -i input.css -o ..\src\SyncBridge\wwwroot\app.css --minify
pause
