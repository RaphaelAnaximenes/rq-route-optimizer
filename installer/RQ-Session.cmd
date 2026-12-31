@echo off
rem Wrapper fixo do RQ Route Optimizer. Recebe somente o GUID da sessao.
setlocal EnableExtensions DisableDelayedExpansion
title RQ Route Optimizer - sessao
"%~dp0RQRouteOptimizer.Cli.exe" session --id "%~1"
exit /b %ERRORLEVEL%
