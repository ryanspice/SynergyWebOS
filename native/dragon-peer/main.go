// Command dragon-peer is an opt-in, unprivileged participant. It never
// modifies desktop settings or starts a compatibility bridge. Only the
// explicitly launched webOS input sink can operate the TV's virtual devices.
package main

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"net"
	"os"
	"regexp"
	"strings"
	"time"
)

var nameRE = regexp.MustCompile("^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$")

func validName(s string) bool { return nameRE.MatchString(s) }

func validateNames(primary, expected, participant string) error {
	if !validName(primary) || (expected != "" && (!validName(expected) || !strings.EqualFold(expected, primary))) {
		return errors.New("unexpected Dragon primary name")
	}
	if participant != "" && (!validName(participant) || strings.EqualFold(participant, primary)) {
		return errors.New("choose a distinct participant name")
	}
	return nil
}

func run() error {
	server := flag.String("primary", "", "private IPv4 of the Dragon primary")
	expected := flag.String("expect-primary", "", "stop before joining if the primary reports another hostname")
	join := flag.String("join", "", "unique new device identity, requires interactive approval")
	store := flag.Bool("save-device", false, "retain enrollment for verification in a new private TV file on fd 3")
	resume := flag.String("resume", "", "check an existing device using its private read-only file on fd 3")
	checkProfile := flag.Bool("check-profile", false, "read this TV's registration flags from the primary on resume")
	display := flag.Bool("register-display", false, "register only this TV's missing 1920x1080 logical display")
	online := flag.Duration("online", 0, "answer paired primary Ping on the TV for 5s to 1h")
	renew := flag.Bool("renew-address", false, "renew only this member's LAN address into a new file on fd 4")
	inputMode := flag.String("input", "", "online only: register-new, register-existing, check or session via the local input sink")
	flag.Parse()
	if *display {
		if *online != 0 || *inputMode != "" {
			return errors.New("unexpected display arguments")
		}
		*checkProfile = true
	}
	var input *inputCheck
	if *inputMode != "" {
		if *online < 10*time.Second || (*inputMode != "register-new" && *inputMode != "register-existing" && *inputMode != "check" && *inputMode != "session") {
			return errors.New("invalid input check")
		}
		input = &inputCheck{slot: os.NewFile(4, "TV input identity"), create: *inputMode == "register-new", register: *inputMode == "register-new" || *inputMode == "register-existing", session: *inputMode == "session"}
		if input.slot == nil {
			return badSlot
		}
		defer input.slot.Close()
		if err := validateSlot(input.slot, input.create); err != nil {
			return err
		}
	}
	if *online != 0 {
		if *online < 5*time.Second || *online > time.Hour {
			return errors.New("invalid presence duration")
		}
		*checkProfile = true
	}
	if flag.NArg() != 0 || ((*renew || *checkProfile) && *resume == "") || (*renew && *checkProfile) {
		return errors.New("unexpected arguments")
	}
	if (*store && *join == "") || (*resume != "" && *join != "") || ((*store || *resume != "") && !validName(*expected)) {
		return errors.New("use an expected primary and either join with save-device or resume")
	}
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	e, err := discover(ctx, net.JoinHostPort(*server, "24801"))
	if err != nil {
		return err
	}
	defer e.transport.CloseIdleConnections()
	info, err := e.primary(ctx)
	if err != nil {
		return err
	}
	name := *join
	if *resume != "" {
		name = *resume
	}
	if err := validateNames(info.host, *expected, name); err != nil {
		return err
	}
	var slot *os.File
	if *store || *resume != "" {
		slot, err = identityFile(*store)
		if err != nil {
			return err
		}
		defer slot.Close()
		if *resume != "" {
			remote, err := restoreIdentity(slot, e, info, name)
			if err != nil {
				return err
			}
			if err := reportMember(remote, name); err != nil {
				return err
			}
			if *renew {
				out := os.NewFile(4, "new device identity")
				if out == nil {
					return badSlot
				}
				defer out.Close()
				if err := renewAddress(remote, info, name, out); err != nil {
					return err
				}
				fmt.Println("TV address renewal verified in separate slot")
				return nil
			}
			if *checkProfile {
				return reportProfile(remote, info, name, *online, input, *display)
			}
			return nil
		}
	}
	fmt.Println("Dragon primary discovered · protocol 1 · unpaired")
	if *join == "" {
		return nil
	}
	return attended(e, info, *join, slot)
}
func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}
