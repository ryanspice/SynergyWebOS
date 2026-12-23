# Only fixture binaries are used. No listener, network or real settings.
file(MAKE_DIRECTORY "${sandbox}")
configure_file( "${launcher}" "${sandbox}/quiet.exe" COPYONLY)
configure_file( "${fixture}" "${sandbox}/synergy-input-bridge.exe" COPYONLY)
execute_process(COMMAND "${sandbox}/quiet.exe" --cert "folder with spaces\\test.pem" --listen 127.0.0.1
                RESULT_VARIABLE status TIMEOUT 6)
if(NOT status STREQUAL "73")
  message(FATAL_ERROR "Windowless child/argument test failed with ${status}")
endif()
