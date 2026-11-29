/* SPDX-License-Identifier: GPL-2.0-only */
/*
 * Shared kernel/user ABI for the NekoDrop NetAdapterCx virtual Ethernet driver
 * (nekodrop_vnic.sys, *IfType = 6 / IF_TYPE_ETHERNET_CSMACD).
 */
#pragma once

#ifdef _KERNEL_MODE
#include <ntddk.h>
#else
#include <stdint.h>
#include <winioctl.h>
#endif

#define NEKODROP_VNIC_ABI_VERSION      1u
#define NEKODROP_VNIC_DRV_MAJOR        1u
#define NEKODROP_VNIC_DRV_MINOR        0u
#define NEKODROP_VNIC_DRV_BUILD        0u
#define NEKODROP_VNIC_DRV_REV          0u

#define NEKODROP_VNIC_MTU              1500u
#define NEKODROP_VNIC_MIN_FRAME_SIZE   14u
#define NEKODROP_VNIC_MAX_FRAME_SIZE   2048u

/* Hardware ID registered in nekodrop_vnic.inf (lowercase as stored in ComponentId). */
#define NEKODROP_VNIC_HWID_A           "root\\nekodrop_vnic"
#define NEKODROP_VNIC_HWID_W           L"ROOT\\NEKODROP_VNIC"

/* Symbolic link prefix: \\.\Global\NekoDropVnic_<NetCfgInstanceId> */
#define NEKODROP_VNIC_SYMLINK_PREFIX_A "\\\\.\\Global\\NekoDropVnic_"
#define NEKODROP_VNIC_SYMLINK_PREFIX_W L"\\DosDevices\\Global\\NekoDropVnic_"
#define NEKODROP_VNIC_DEVNAME_PREFIX_W L"\\Device\\NekoDropVnic_"

/* Control codes: FILE_READ_ACCESS | FILE_WRITE_ACCESS reinforces the
 * SYSTEM/Administrators-only SDDL on the control device object. */
#define NEKODROP_VNIC_CTL(code) \
  CTL_CODE(FILE_DEVICE_NETWORK, (code), METHOD_BUFFERED, (FILE_READ_ACCESS | FILE_WRITE_ACCESS))

#define IOCTL_NEKODROP_VNIC_GET_INFO         NEKODROP_VNIC_CTL(0x800)
#define IOCTL_NEKODROP_VNIC_GET_MAC          NEKODROP_VNIC_CTL(0x801)
#define IOCTL_NEKODROP_VNIC_SET_MAC          NEKODROP_VNIC_CTL(0x802)
#define IOCTL_NEKODROP_VNIC_SET_MEDIA_STATUS NEKODROP_VNIC_CTL(0x803)
#define IOCTL_NEKODROP_VNIC_GET_STATS        NEKODROP_VNIC_CTL(0x804)

#pragma pack(push, 1)

typedef struct _NEKODROP_VNIC_INFO {
  unsigned int abi_version;
  unsigned int driver_major;
  unsigned int driver_minor;
  unsigned int driver_build;
  unsigned int driver_rev;
  unsigned int mtu;
  unsigned int max_frame_size;
  unsigned int media_connected;
  unsigned long long net_luid;
  unsigned char current_mac[6];
  unsigned char permanent_mac[6];
  unsigned int reserved;
} NEKODROP_VNIC_INFO;

typedef struct _NEKODROP_VNIC_STATS {
  unsigned long long tx_frames;
  unsigned long long tx_bytes;
  unsigned long long tx_dropped_queue_full;
  unsigned long long tx_dropped_disconnected;
  unsigned long long tx_dropped_invalid;
  unsigned long long rx_frames;
  unsigned long long rx_bytes;
  unsigned long long rx_dropped_queue_full;
  unsigned long long rx_dropped_disconnected;
  unsigned long long rx_dropped_invalid;
  unsigned int pending_tx_frames;
  unsigned int pending_rx_frames;
  unsigned int open_count;
  unsigned int link_changes;
} NEKODROP_VNIC_STATS;

#pragma pack(pop)
