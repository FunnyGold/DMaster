@echo off
rem 一键准备安装：打开 Edge 的扩展页 + 在资源管理器里选中扩展文件夹
start "" msedge "edge://extensions"
explorer /select,"%~dp0."