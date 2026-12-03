#!/bin/sh
# Provisioning runs in the background; SigNoz replaces this shell so it keeps PID 1 and gets the stop signal itself.
# The image has no /var/lib/signoz: without a data volume (WithDataVolume) SigNoz could not open its SQLite file there and stopped.
mkdir -p /var/lib/signoz
sh "$(dirname "$0")/provision.sh" &
cd /root
exec ./signoz server
