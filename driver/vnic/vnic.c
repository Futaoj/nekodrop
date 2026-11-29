/* SPDX-License-Identifier: GPL-2.0-only */
/*
 * nekodrop_vnic: NetAdapterCx 2.1 virtual Ethernet adapter (*IfType = 6,
 * IF_TYPE_ETHERNET_CSMACD) for NekoDrop concurrent Wi-Fi + AirDrop mode.
 *
 * Replaces OpenVPN's tap-windows6 (*IfType = 53, IF_TYPE_PROP_VIRTUAL) so
 * Windows and sing-tun based proxies (FlClash, mihomo, sing-box) recognize
 * the adapter natively as standard Ethernet during auto-detect-interface.
 *
 * Data path:
 *   - OS TX (NetAdapterCx TxAdvance) -> user-mode ReadFile (overlapped direct I/O)
 *     Hot path copies directly from NET_FRAGMENT virtual addresses into a waiting
 *     ReadFile request with zero intermediate allocation; otherwise buffers in a
 *     bounded NonPagedPoolNx lookaside slab queue.
 *   - User-mode WriteFile -> OS RX (NetAdapterCx RxAdvance)
 *     Copies frame into a NonPagedPoolNx lookaside slab, queues it for RxAdvance,
 *     notifies NetAdapterCx, and completes WriteFile immediately.
 *
 * Control path:
 *   - Exclusive WDF Control Device per adapter instance, named
 *     \Device\NekoDropVnic_<NetCfgInstanceId> with symbolic link
 *     \DosDevices\Global\NekoDropVnic_<NetCfgInstanceId>.
 *   - Protected by SDDL_DEVOBJ_SYS_ALL_ADM_ALL + FILE_DEVICE_SECURE_OPEN.
 *   - Closing the handle (or killing the user-mode daemon) automatically cancels
 *     pending reads, drops link state to Disconnected, and drains all queues.
 */

#include <ntddk.h>
#include <wdf.h>
#include <wdmsec.h>
#include <ntstrsafe.h>
#include <netadaptercx.h>
#include <net/virtualaddress.h>

#include "vnic_ioctl.h"

#define VNIC_POOL_TAG              'ciVN'
#define VNIC_LINK_SPEED_BPS        1000000000ULL /* 1 Gbps */
#define VNIC_MAX_TX_QUEUED         512u
#define VNIC_MAX_RX_QUEUED         1024u
#define VNIC_TX_RING_HINT          256u
#define VNIC_RX_RING_HINT          512u

#define VNIC_LOG(fmt, ...) \
  DbgPrintEx(DPFLTR_IHVNETWORK_ID, DPFLTR_INFO_LEVEL, "nekodrop_vnic: " fmt "\n", __VA_ARGS__)

typedef struct _VNIC_FRAME {
  LIST_ENTRY Link;
  ULONG Length;
  UCHAR Data[NEKODROP_VNIC_MAX_FRAME_SIZE];
} VNIC_FRAME;

typedef struct _VNIC_DEVICE {
  WDFDEVICE Device;
  NETADAPTER Adapter;
  WDFDEVICE ControlDevice;
  WDFQUEUE ControlIoQueue;
  WDFQUEUE PendingReadQueue;

  BOOLEAN LookasideInit;
  NPAGED_LOOKASIDE_LIST FrameLookaside;

  UCHAR PermanentMac[6];
  UCHAR CurrentMac[6];
  NET_LUID NetLuid;

  KSPIN_LOCK TxLock;
  LIST_ENTRY TxList;
  ULONG TxQueued;

  KSPIN_LOCK RxLock;
  LIST_ENTRY RxList;
  ULONG RxQueued;
  NETPACKETQUEUE RxQueue;
  BOOLEAN RxQueueActive;
  LONG RxNotifyEnabled;

  volatile LONG ClientOpen;
  volatile LONG MediaConnected;
  volatile LONG PacketFilter;
  volatile LONG OpenCount;
  volatile LONG LinkChanges;

  /* Statistics (updated with InterlockedAdd64 / InterlockedIncrement64). */
  volatile LONG64 TxFrames;
  volatile LONG64 TxBytes;
  volatile LONG64 TxDroppedQueueFull;
  volatile LONG64 TxDroppedDisconnected;
  volatile LONG64 TxDroppedInvalid;
  volatile LONG64 RxFrames;
  volatile LONG64 RxBytes;
  volatile LONG64 RxDroppedQueueFull;
  volatile LONG64 RxDroppedDisconnected;
  volatile LONG64 RxDroppedInvalid;
} VNIC_DEVICE;

WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(VNIC_DEVICE, VnicGetDevice)

typedef struct _VNIC_ADAPTER_CTX {
  VNIC_DEVICE *Dev;
} VNIC_ADAPTER_CTX;

WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(VNIC_ADAPTER_CTX, VnicGetAdapter)

typedef struct _VNIC_CTRL_CTX {
  VNIC_DEVICE *Dev;
} VNIC_CTRL_CTX;

WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(VNIC_CTRL_CTX, VnicGetCtrl)

typedef struct _VNIC_QUEUE_CTX {
  VNIC_DEVICE *Dev;
  const NET_RING_COLLECTION *Rings;
  NET_EXTENSION VaExtension;
  volatile LONG NotifyEnabled;
} VNIC_QUEUE_CTX;

WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(VNIC_QUEUE_CTX, VnicGetQueue)

DRIVER_INITIALIZE DriverEntry;
static EVT_WDF_DRIVER_DEVICE_ADD VnicEvtDeviceAdd;
static EVT_WDF_DEVICE_PREPARE_HARDWARE VnicEvtPrepareHardware;
static EVT_WDF_DEVICE_RELEASE_HARDWARE VnicEvtReleaseHardware;
static EVT_WDF_OBJECT_CONTEXT_CLEANUP VnicEvtDeviceCleanup;

static EVT_NET_ADAPTER_CREATE_TXQUEUE VnicEvtCreateTxQueue;
static EVT_NET_ADAPTER_CREATE_RXQUEUE VnicEvtCreateRxQueue;
static EVT_NET_ADAPTER_SET_RECEIVE_FILTER VnicEvtSetReceiveFilter;

static EVT_PACKET_QUEUE_ADVANCE VnicTxAdvance;
static EVT_PACKET_QUEUE_SET_NOTIFICATION_ENABLED VnicTxSetNotificationEnabled;
static EVT_PACKET_QUEUE_CANCEL VnicTxCancel;

static EVT_PACKET_QUEUE_START VnicRxStart;
static EVT_PACKET_QUEUE_STOP VnicRxStop;
static EVT_PACKET_QUEUE_ADVANCE VnicRxAdvance;
static EVT_PACKET_QUEUE_SET_NOTIFICATION_ENABLED VnicRxSetNotificationEnabled;
static EVT_PACKET_QUEUE_CANCEL VnicRxCancel;

static EVT_WDF_DEVICE_FILE_CREATE VnicCtrlFileCreate;
static EVT_WDF_FILE_CLEANUP VnicCtrlFileCleanup;
static EVT_WDF_IO_QUEUE_IO_READ VnicCtrlIoRead;
static EVT_WDF_IO_QUEUE_IO_WRITE VnicCtrlIoWrite;
static EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL VnicCtrlIoDeviceControl;

/* ------------------------------------------------------------- MAC helpers */

static BOOLEAN VnicIsValidUnicastMac(_In_reads_(6) const UCHAR Mac[6]) {
  if ((Mac[0] & 0x01) != 0) {
    return FALSE; /* multicast / broadcast bit set */
  }
  if ((Mac[0] | Mac[1] | Mac[2] | Mac[3] | Mac[4] | Mac[5]) == 0) {
    return FALSE; /* all-zero MAC */
  }
  return TRUE;
}

static INT VnicHexNibble(_In_ WCHAR ch) {
  if (ch >= L'0' && ch <= L'9') return (INT)(ch - L'0');
  if (ch >= L'A' && ch <= L'F') return (INT)(ch - L'A' + 10);
  if (ch >= L'a' && ch <= L'f') return (INT)(ch - L'a' + 10);
  return -1;
}

/* Parses 12 hex digits (optionally separated by ':' or '-') into a valid
 * unicast MAC. Accepts factory OUI MACs as well as locally administered MACs. */
static BOOLEAN VnicParseMacString(_In_ PCUNICODE_STRING Str, _Out_writes_(6) UCHAR Mac[6]) {
  USHORT count = Str->Length / sizeof(WCHAR);
  UCHAR hex[12];
  ULONG digits = 0;

  for (USHORT i = 0; i < count; i++) {
    WCHAR ch = Str->Buffer[i];
    if (ch == L':' || ch == L'-' || ch == L' ') {
      continue;
    }
    INT nib = VnicHexNibble(ch);
    if (nib < 0 || digits >= 12) {
      return FALSE;
    }
    hex[digits++] = (UCHAR)nib;
  }
  if (digits != 12) {
    return FALSE;
  }
  for (ULONG i = 0; i < 6; i++) {
    Mac[i] = (UCHAR)((hex[2 * i] << 4) | hex[2 * i + 1]);
  }
  return VnicIsValidUnicastMac(Mac);
}

/* Deterministic locally administered unicast MAC derived from NetCfgInstanceId
 * (or NetLuid) so DHCP leases remain stable across reboots. */
static VOID VnicGenerateDefaultMac(_In_opt_ PCUNICODE_STRING InstanceId,
                                   _In_ ULONG64 NetLuidValue,
                                   _Out_writes_(6) UCHAR Mac[6]) {
  ULONG64 hash = 14695981039346656037ULL ^ NetLuidValue;
  if (InstanceId != NULL && InstanceId->Buffer != NULL) {
    USHORT chars = InstanceId->Length / sizeof(WCHAR);
    for (USHORT i = 0; i < chars; i++) {
      hash ^= (ULONG64)InstanceId->Buffer[i];
      hash *= 1099511628211ULL;
    }
  } else {
    hash *= 1099511628211ULL;
  }
  Mac[0] = 0x02; /* locally administered, unicast */
  Mac[1] = 0x4E; /* 'N' */
  Mac[2] = 0x4B; /* 'K' */
  Mac[3] = (UCHAR)((hash >> 16) & 0xFF);
  Mac[4] = (UCHAR)((hash >> 8) & 0xFF);
  Mac[5] = (UCHAR)(hash & 0xFF);
  if ((Mac[3] | Mac[4] | Mac[5]) == 0) {
    Mac[5] = 0x01;
  }
}

/* ----------------------------------------------------------- queue helpers */

static VOID VnicDrainFrameList(_Inout_ PKSPIN_LOCK Lock,
                               _Inout_ PLIST_ENTRY ListHead,
                               _Inout_ PULONG Count,
                               _Inout_ PNPAGED_LOOKASIDE_LIST Lookaside) {
  LIST_ENTRY local;
  KIRQL irql;

  InitializeListHead(&local);
  KeAcquireSpinLock(Lock, &irql);
  while (!IsListEmpty(ListHead)) {
    PLIST_ENTRY entry = RemoveHeadList(ListHead);
    InsertTailList(&local, entry);
  }
  *Count = 0;
  KeReleaseSpinLock(Lock, irql);

  while (!IsListEmpty(&local)) {
    PLIST_ENTRY entry = RemoveHeadList(&local);
    VNIC_FRAME *frame = CONTAINING_RECORD(entry, VNIC_FRAME, Link);
    ExFreeToNPagedLookasideList(Lookaside, frame);
  }
}

static VOID VnicCancelAllPendingReads(_In_ VNIC_DEVICE *Dev) {
  if (Dev->PendingReadQueue == NULL) {
    return;
  }
  for (;;) {
    WDFREQUEST req = NULL;
    NTSTATUS st = WdfIoQueueRetrieveNextRequest(Dev->PendingReadQueue, &req);
    if (!NT_SUCCESS(st) || req == NULL) {
      break;
    }
    WdfRequestComplete(req, STATUS_CANCELLED);
  }
}

static VOID VnicSetLinkState(_In_ VNIC_DEVICE *Dev, _In_ BOOLEAN Connected) {
  LONG prev = InterlockedExchange(&Dev->MediaConnected, Connected ? 1 : 0);
  NET_ADAPTER_LINK_STATE state;

  if (Connected) {
    NET_ADAPTER_LINK_STATE_INIT(
        &state,
        VNIC_LINK_SPEED_BPS,
        MediaConnectStateConnected,
        MediaDuplexStateFull,
        NetAdapterPauseFunctionTypeUnsupported,
        NetAdapterAutoNegotiationFlagNone);
  } else {
    NET_ADAPTER_LINK_STATE_INIT_DISCONNECTED(&state);
  }

  NetAdapterSetLinkState(Dev->Adapter, &state);
  if ((prev != 0) != (Connected != FALSE)) {
    InterlockedIncrement(&Dev->LinkChanges);
    VNIC_LOG("link state -> %s", Connected ? "Connected (1 Gbps)" : "Disconnected");
  }
}

/* ------------------------------------------------------------ TX data path */

static VOID VnicTxAdvance(_In_ NETPACKETQUEUE PacketQueue) {
  VNIC_QUEUE_CTX *q = VnicGetQueue(PacketQueue);
  VNIC_DEVICE *dev = q->Dev;
  NET_RING *pr = NetRingCollectionGetPacketRing(q->Rings);
  NET_RING *fr = NetRingCollectionGetFragmentRing(q->Rings);

  while (pr->BeginIndex != pr->EndIndex) {
    NET_PACKET *pkt = NetRingGetPacketAtIndex(pr, pr->BeginIndex);

    if (!pkt->Ignore && pkt->FragmentCount > 0) {
      ULONG total = 0;
      BOOLEAN overflow = FALSE;
      UINT32 fi = pkt->FragmentIndex;
      for (UINT16 i = 0; i < pkt->FragmentCount; i++, fi = NetRingIncrementIndex(fr, fi)) {
        NET_FRAGMENT *frag = NetRingGetFragmentAtIndex(fr, fi);
        if (frag->ValidLength > NEKODROP_VNIC_MAX_FRAME_SIZE ||
            total + (ULONG)frag->ValidLength > NEKODROP_VNIC_MAX_FRAME_SIZE) {
          overflow = TRUE;
          break;
        }
        total += (ULONG)frag->ValidLength;
      }

      if (overflow || total < NEKODROP_VNIC_MIN_FRAME_SIZE) {
        InterlockedIncrement64(&dev->TxDroppedInvalid);
      } else if (!InterlockedCompareExchange(&dev->ClientOpen, 0, 0) ||
                 !InterlockedCompareExchange(&dev->MediaConnected, 0, 0)) {
        InterlockedIncrement64(&dev->TxDroppedDisconnected);
      } else {
        WDFREQUEST pendingRead = NULL;
        VNIC_FRAME *dropped = NULL;
        KIRQL irql;

        /* Lock order: TxLock -> WDF manual queue lock. */
        KeAcquireSpinLock(&dev->TxLock, &irql);
        if (InterlockedCompareExchange(&dev->ClientOpen, 0, 0) &&
            dev->PendingReadQueue != NULL &&
            IsListEmpty(&dev->TxList)) {
          if (!NT_SUCCESS(WdfIoQueueRetrieveNextRequest(dev->PendingReadQueue, &pendingRead))) {
            pendingRead = NULL;
          }
        }

        if (pendingRead != NULL) {
          /* Fast path: copy straight from NET_FRAGMENTs into user-mode ReadFile buffer. */
          PVOID outBuf = NULL;
          size_t outLen = 0;
          NTSTATUS st = WdfRequestRetrieveOutputBuffer(pendingRead, total, &outBuf, &outLen);
          KeReleaseSpinLock(&dev->TxLock, irql);

          if (NT_SUCCESS(st) && outBuf != NULL && outLen >= total) {
            ULONG off = 0;
            fi = pkt->FragmentIndex;
            for (UINT16 i = 0; i < pkt->FragmentCount; i++, fi = NetRingIncrementIndex(fr, fi)) {
              NET_FRAGMENT *frag = NetRingGetFragmentAtIndex(fr, fi);
              const NET_FRAGMENT_VIRTUAL_ADDRESS *va =
                  NetExtensionGetFragmentVirtualAddress(&q->VaExtension, fi);
              RtlCopyMemory((PUCHAR)outBuf + off,
                            (const UCHAR *)va->VirtualAddress + frag->Offset,
                            (SIZE_T)frag->ValidLength);
              off += (ULONG)frag->ValidLength;
            }
            InterlockedIncrement64(&dev->TxFrames);
            InterlockedAdd64(&dev->TxBytes, (LONG64)total);
            WdfRequestCompleteWithInformation(pendingRead, STATUS_SUCCESS, total);
          } else {
            InterlockedIncrement64(&dev->TxDroppedInvalid);
            WdfRequestComplete(pendingRead, STATUS_BUFFER_TOO_SMALL);
          }
        } else {
          /* Buffered path: allocate from NonPagedPoolNx lookaside list. */
          KeReleaseSpinLock(&dev->TxLock, irql);

          VNIC_FRAME *frame = (VNIC_FRAME *)ExAllocateFromNPagedLookasideList(&dev->FrameLookaside);
          if (frame == NULL) {
            InterlockedIncrement64(&dev->TxDroppedQueueFull);
          } else {
            ULONG off = 0;
            fi = pkt->FragmentIndex;
            for (UINT16 i = 0; i < pkt->FragmentCount; i++, fi = NetRingIncrementIndex(fr, fi)) {
              NET_FRAGMENT *frag = NetRingGetFragmentAtIndex(fr, fi);
              const NET_FRAGMENT_VIRTUAL_ADDRESS *va =
                  NetExtensionGetFragmentVirtualAddress(&q->VaExtension, fi);
              RtlCopyMemory(frame->Data + off,
                            (const UCHAR *)va->VirtualAddress + frag->Offset,
                            (SIZE_T)frag->ValidLength);
              off += (ULONG)frag->ValidLength;
            }
            frame->Length = total;

            VNIC_FRAME *deliverFrame = NULL;
            WDFREQUEST lateRead = NULL;

            KeAcquireSpinLock(&dev->TxLock, &irql);
            if (!InterlockedCompareExchange(&dev->ClientOpen, 0, 0)) {
              dropped = frame;
              InterlockedIncrement64(&dev->TxDroppedDisconnected);
            } else {
              if (dev->TxQueued >= VNIC_MAX_TX_QUEUED && !IsListEmpty(&dev->TxList)) {
                PLIST_ENTRY oldEntry = RemoveHeadList(&dev->TxList);
                dropped = CONTAINING_RECORD(oldEntry, VNIC_FRAME, Link);
                dev->TxQueued--;
                InterlockedIncrement64(&dev->TxDroppedQueueFull);
              }
              InsertTailList(&dev->TxList, &frame->Link);
              dev->TxQueued++;
              InterlockedIncrement64(&dev->TxFrames);
              InterlockedAdd64(&dev->TxBytes, (LONG64)total);

              /* Maintain invariant: TxList and PendingReadQueue are never both
               * non-empty. A ReadFile may have queued while TxLock was released
               * for the lookaside allocation and copy above. */
              if (dev->PendingReadQueue != NULL && !IsListEmpty(&dev->TxList)) {
                if (NT_SUCCESS(WdfIoQueueRetrieveNextRequest(dev->PendingReadQueue, &lateRead))) {
                  PLIST_ENTRY head = RemoveHeadList(&dev->TxList);
                  deliverFrame = CONTAINING_RECORD(head, VNIC_FRAME, Link);
                  dev->TxQueued--;
                }
              }
            }
            KeReleaseSpinLock(&dev->TxLock, irql);

            if (dropped != NULL) {
              ExFreeToNPagedLookasideList(&dev->FrameLookaside, dropped);
            }

            if (lateRead != NULL && deliverFrame != NULL) {
              PVOID outBuf = NULL;
              size_t outLen = 0;
              NTSTATUS st = WdfRequestRetrieveOutputBuffer(lateRead, deliverFrame->Length, &outBuf, &outLen);
              if (NT_SUCCESS(st) && outBuf != NULL && outLen >= deliverFrame->Length) {
                ULONG len = deliverFrame->Length;
                RtlCopyMemory(outBuf, deliverFrame->Data, len);
                ExFreeToNPagedLookasideList(&dev->FrameLookaside, deliverFrame);
                WdfRequestCompleteWithInformation(lateRead, STATUS_SUCCESS, len);
              } else {
                ExFreeToNPagedLookasideList(&dev->FrameLookaside, deliverFrame);
                WdfRequestComplete(lateRead, STATUS_BUFFER_TOO_SMALL);
              }
            }
          }
        }
      }
    }

    /* Advance packet and fragment rings immediately so NetAdapterCx reclaims TX buffers. */
    if (pkt->FragmentCount > 0) {
      UINT32 nextFrag = pkt->FragmentIndex;
      for (UINT16 i = 0; i < pkt->FragmentCount; i++) {
        nextFrag = NetRingIncrementIndex(fr, nextFrag);
      }
      fr->BeginIndex = nextFrag;
      fr->NextIndex = fr->BeginIndex;
    }
    pr->BeginIndex = NetRingIncrementIndex(pr, pr->BeginIndex);
    pr->NextIndex = pr->BeginIndex;
  }
}

static VOID VnicTxSetNotificationEnabled(_In_ NETPACKETQUEUE PacketQueue, _In_ BOOLEAN Enabled) {
  InterlockedExchange(&VnicGetQueue(PacketQueue)->NotifyEnabled, Enabled ? 1 : 0);
}

static VOID VnicTxCancel(_In_ NETPACKETQUEUE PacketQueue) {
  VNIC_QUEUE_CTX *q = VnicGetQueue(PacketQueue);
  NET_RING *pr = NetRingCollectionGetPacketRing(q->Rings);
  NET_RING *fr = NetRingCollectionGetFragmentRing(q->Rings);

  while (pr->BeginIndex != pr->EndIndex) {
    NetRingGetPacketAtIndex(pr, pr->BeginIndex)->Ignore = 1;
    pr->BeginIndex = NetRingIncrementIndex(pr, pr->BeginIndex);
  }
  pr->NextIndex = pr->BeginIndex;
  fr->BeginIndex = fr->NextIndex = fr->EndIndex;
}

static NTSTATUS VnicEvtCreateTxQueue(_In_ NETADAPTER Adapter, _Inout_ NETTXQUEUE_INIT *TxQueueInit) {
  VNIC_DEVICE *dev = VnicGetAdapter(Adapter)->Dev;
  WDF_OBJECT_ATTRIBUTES attrs;
  NET_PACKET_QUEUE_CONFIG cfg;
  NETPACKETQUEUE queue = NULL;
  NET_EXTENSION_QUERY query;
  NTSTATUS st;

  WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attrs, VNIC_QUEUE_CTX);
  NET_PACKET_QUEUE_CONFIG_INIT(&cfg, VnicTxAdvance, VnicTxSetNotificationEnabled, VnicTxCancel);

  st = NetTxQueueCreate(TxQueueInit, &attrs, &cfg, &queue);
  if (!NT_SUCCESS(st)) {
    return st;
  }

  VNIC_QUEUE_CTX *q = VnicGetQueue(queue);
  q->Dev = dev;
  q->Rings = NetTxQueueGetRingCollection(queue);
  q->NotifyEnabled = 0;

  NET_EXTENSION_QUERY_INIT(&query,
                           NET_FRAGMENT_EXTENSION_VIRTUAL_ADDRESS_NAME,
                           NET_FRAGMENT_EXTENSION_VIRTUAL_ADDRESS_VERSION_1,
                           NetExtensionTypeFragment);
  NetTxQueueGetExtension(queue, &query, &q->VaExtension);
  if (!q->VaExtension.Enabled) {
    return STATUS_NOT_SUPPORTED;
  }
  return STATUS_SUCCESS;
}

/* ------------------------------------------------------------ RX data path */

static VOID VnicRxStart(_In_ NETPACKETQUEUE PacketQueue) {
  VNIC_DEVICE *dev = VnicGetQueue(PacketQueue)->Dev;
  KIRQL irql;

  KeAcquireSpinLock(&dev->RxLock, &irql);
  dev->RxQueue = PacketQueue;
  dev->RxQueueActive = TRUE;
  dev->RxNotifyEnabled = 0;
  KeReleaseSpinLock(&dev->RxLock, irql);
}

static VOID VnicRxStop(_In_ NETPACKETQUEUE PacketQueue) {
  VNIC_DEVICE *dev = VnicGetQueue(PacketQueue)->Dev;
  KIRQL irql;

  KeAcquireSpinLock(&dev->RxLock, &irql);
  if (dev->RxQueue == PacketQueue) {
    dev->RxQueueActive = FALSE;
    dev->RxNotifyEnabled = 0;
    dev->RxQueue = NULL;
  }
  KeReleaseSpinLock(&dev->RxLock, irql);

  VnicDrainFrameList(&dev->RxLock, &dev->RxList, &dev->RxQueued, &dev->FrameLookaside);
}

static VOID VnicRxAdvance(_In_ NETPACKETQUEUE PacketQueue) {
  VNIC_QUEUE_CTX *q = VnicGetQueue(PacketQueue);
  VNIC_DEVICE *dev = q->Dev;
  NET_RING *pr = NetRingCollectionGetPacketRing(q->Rings);
  NET_RING *fr = NetRingCollectionGetFragmentRing(q->Rings);

  while (pr->BeginIndex != pr->EndIndex && fr->BeginIndex != fr->EndIndex) {
    VNIC_FRAME *frame = NULL;
    KIRQL irql;

    KeAcquireSpinLock(&dev->RxLock, &irql);
    if (!IsListEmpty(&dev->RxList)) {
      PLIST_ENTRY entry = RemoveHeadList(&dev->RxList);
      frame = CONTAINING_RECORD(entry, VNIC_FRAME, Link);
      dev->RxQueued--;
    }
    KeReleaseSpinLock(&dev->RxLock, irql);

    if (frame == NULL) {
      break;
    }

    UINT32 fi = fr->BeginIndex;
    NET_FRAGMENT *frag = NetRingGetFragmentAtIndex(fr, fi);
    const NET_FRAGMENT_VIRTUAL_ADDRESS *va =
        NetExtensionGetFragmentVirtualAddress(&q->VaExtension, fi);

    if (frame->Length <= frag->Capacity) {
      RtlCopyMemory(va->VirtualAddress, frame->Data, frame->Length);
      frag->ValidLength = frame->Length;
      frag->Offset = 0;

      NET_PACKET *pkt = NetRingGetPacketAtIndex(pr, pr->BeginIndex);
      pkt->FragmentIndex = fi;
      pkt->FragmentCount = 1;
      pkt->Ignore = 0;
      RtlZeroMemory(&pkt->Layout, sizeof(pkt->Layout));

      InterlockedIncrement64(&dev->RxFrames);
      InterlockedAdd64(&dev->RxBytes, (LONG64)frame->Length);

      fr->BeginIndex = NetRingIncrementIndex(fr, fr->BeginIndex);
      fr->NextIndex = fr->BeginIndex;
      pr->BeginIndex = NetRingIncrementIndex(pr, pr->BeginIndex);
      pr->NextIndex = pr->BeginIndex;
    } else {
      InterlockedIncrement64(&dev->RxDroppedInvalid);
    }

    ExFreeToNPagedLookasideList(&dev->FrameLookaside, frame);
  }
}

static VOID VnicRxSetNotificationEnabled(_In_ NETPACKETQUEUE PacketQueue, _In_ BOOLEAN Enabled) {
  VNIC_DEVICE *dev = VnicGetQueue(PacketQueue)->Dev;
  KIRQL irql;

  KeAcquireSpinLock(&dev->RxLock, &irql);
  if (Enabled && dev->RxQueueActive && !IsListEmpty(&dev->RxList)) {
    /* Packet arrived after RxAdvance drained before notification was re-enabled. */
    dev->RxNotifyEnabled = 0;
    NetRxQueueNotifyMoreReceivedPacketsAvailable(PacketQueue);
  } else {
    dev->RxNotifyEnabled = Enabled ? 1 : 0;
  }
  KeReleaseSpinLock(&dev->RxLock, irql);
}

static VOID VnicRxCancel(_In_ NETPACKETQUEUE PacketQueue) {
  VNIC_QUEUE_CTX *q = VnicGetQueue(PacketQueue);
  NET_RING *pr = NetRingCollectionGetPacketRing(q->Rings);
  NET_RING *fr = NetRingCollectionGetFragmentRing(q->Rings);

  while (pr->BeginIndex != pr->EndIndex) {
    NetRingGetPacketAtIndex(pr, pr->BeginIndex)->Ignore = 1;
    pr->BeginIndex = NetRingIncrementIndex(pr, pr->BeginIndex);
  }
  pr->NextIndex = pr->BeginIndex;
  fr->BeginIndex = fr->NextIndex = fr->EndIndex;
}

static NTSTATUS VnicEvtCreateRxQueue(_In_ NETADAPTER Adapter, _Inout_ NETRXQUEUE_INIT *RxQueueInit) {
  VNIC_DEVICE *dev = VnicGetAdapter(Adapter)->Dev;
  WDF_OBJECT_ATTRIBUTES attrs;
  NET_PACKET_QUEUE_CONFIG cfg;
  NETPACKETQUEUE queue = NULL;
  NET_EXTENSION_QUERY query;
  NTSTATUS st;

  WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&attrs, VNIC_QUEUE_CTX);
  NET_PACKET_QUEUE_CONFIG_INIT(&cfg, VnicRxAdvance, VnicRxSetNotificationEnabled, VnicRxCancel);
  cfg.EvtStart = VnicRxStart;
  cfg.EvtStop = VnicRxStop;

  st = NetRxQueueCreate(RxQueueInit, &attrs, &cfg, &queue);
  if (!NT_SUCCESS(st)) {
    return st;
  }

  VNIC_QUEUE_CTX *q = VnicGetQueue(queue);
  q->Dev = dev;
  q->Rings = NetRxQueueGetRingCollection(queue);
  q->NotifyEnabled = 0;

  NET_EXTENSION_QUERY_INIT(&query,
                           NET_FRAGMENT_EXTENSION_VIRTUAL_ADDRESS_NAME,
                           NET_FRAGMENT_EXTENSION_VIRTUAL_ADDRESS_VERSION_1,
                           NetExtensionTypeFragment);
  NetRxQueueGetExtension(queue, &query, &q->VaExtension);
  if (!q->VaExtension.Enabled) {
    return STATUS_NOT_SUPPORTED;
  }
  return STATUS_SUCCESS;
}

/* ----------------------------------------------------- control device I/O */

static VOID VnicCtrlFileCreate(_In_ WDFDEVICE ControlDevice,
                               _In_ WDFREQUEST Request,
                               _In_ WDFFILEOBJECT FileObject) {
  VNIC_DEVICE *dev = VnicGetCtrl(ControlDevice)->Dev;
  UNREFERENCED_PARAMETER(FileObject);

  if (InterlockedCompareExchange(&dev->ClientOpen, 1, 0) != 0) {
    WdfRequestComplete(Request, STATUS_SHARING_VIOLATION);
    return;
  }
  InterlockedIncrement(&dev->OpenCount);
  VNIC_LOG("control handle opened (open_count=%ld)", dev->OpenCount);
  WdfRequestComplete(Request, STATUS_SUCCESS);
}

static VOID VnicCtrlFileCleanup(_In_ WDFFILEOBJECT FileObject) {
  WDFDEVICE ctrlDevice = WdfFileObjectGetDevice(FileObject);
  VNIC_DEVICE *dev = VnicGetCtrl(ctrlDevice)->Dev;

  InterlockedExchange(&dev->ClientOpen, 0);
  VnicSetLinkState(dev, FALSE);
  VnicCancelAllPendingReads(dev);
  VnicDrainFrameList(&dev->TxLock, &dev->TxList, &dev->TxQueued, &dev->FrameLookaside);
  VnicDrainFrameList(&dev->RxLock, &dev->RxList, &dev->RxQueued, &dev->FrameLookaside);
  VNIC_LOG("control handle closed; link set Disconnected and queues drained");
}

static VOID VnicCtrlIoRead(_In_ WDFQUEUE Queue, _In_ WDFREQUEST Request, _In_ size_t Length) {
  VNIC_DEVICE *dev = VnicGetCtrl(WdfIoQueueGetDevice(Queue))->Dev;
  VNIC_FRAME *frame = NULL;
  KIRQL irql;
  NTSTATUS st;

  if (Length < NEKODROP_VNIC_MIN_FRAME_SIZE) {
    WdfRequestComplete(Request, STATUS_BUFFER_TOO_SMALL);
    return;
  }

  /* Lock order: TxLock -> WDF manual queue lock. */
  KeAcquireSpinLock(&dev->TxLock, &irql);
  if (!IsListEmpty(&dev->TxList)) {
    PLIST_ENTRY entry = RemoveHeadList(&dev->TxList);
    frame = CONTAINING_RECORD(entry, VNIC_FRAME, Link);
    dev->TxQueued--;
    KeReleaseSpinLock(&dev->TxLock, irql);

    PVOID outBuf = NULL;
    size_t outLen = 0;
    st = WdfRequestRetrieveOutputBuffer(Request, frame->Length, &outBuf, &outLen);
    if (NT_SUCCESS(st) && outBuf != NULL && outLen >= frame->Length) {
      RtlCopyMemory(outBuf, frame->Data, frame->Length);
      ULONG len = frame->Length;
      ExFreeToNPagedLookasideList(&dev->FrameLookaside, frame);
      WdfRequestCompleteWithInformation(Request, STATUS_SUCCESS, len);
    } else {
      ExFreeToNPagedLookasideList(&dev->FrameLookaside, frame);
      WdfRequestComplete(Request, STATUS_BUFFER_TOO_SMALL);
    }
    return;
  }

  st = WdfRequestForwardToIoQueue(Request, dev->PendingReadQueue);
  KeReleaseSpinLock(&dev->TxLock, irql);

  if (!NT_SUCCESS(st)) {
    WdfRequestComplete(Request, st);
  }
}

static VOID VnicCtrlIoWrite(_In_ WDFQUEUE Queue, _In_ WDFREQUEST Request, _In_ size_t Length) {
  VNIC_DEVICE *dev = VnicGetCtrl(WdfIoQueueGetDevice(Queue))->Dev;
  PVOID inBuf = NULL;
  size_t inLen = 0;
  NTSTATUS st;

  if (Length < NEKODROP_VNIC_MIN_FRAME_SIZE || Length > NEKODROP_VNIC_MAX_FRAME_SIZE) {
    InterlockedIncrement64(&dev->RxDroppedInvalid);
    WdfRequestComplete(Request, STATUS_INVALID_BUFFER_SIZE);
    return;
  }

  if (!InterlockedCompareExchange(&dev->MediaConnected, 0, 0)) {
    InterlockedIncrement64(&dev->RxDroppedDisconnected);
    WdfRequestCompleteWithInformation(Request, STATUS_SUCCESS, Length);
    return;
  }

  st = WdfRequestRetrieveInputBuffer(Request, Length, &inBuf, &inLen);
  if (!NT_SUCCESS(st) || inBuf == NULL) {
    InterlockedIncrement64(&dev->RxDroppedInvalid);
    WdfRequestComplete(Request, st);
    return;
  }

  VNIC_FRAME *frame = (VNIC_FRAME *)ExAllocateFromNPagedLookasideList(&dev->FrameLookaside);
  if (frame == NULL) {
    InterlockedIncrement64(&dev->RxDroppedQueueFull);
    WdfRequestCompleteWithInformation(Request, STATUS_SUCCESS, Length);
    return;
  }

  RtlCopyMemory(frame->Data, inBuf, Length);
  frame->Length = (ULONG)Length;

  VNIC_FRAME *dropped = NULL;
  KIRQL irql;
  KeAcquireSpinLock(&dev->RxLock, &irql);
  if (!dev->RxQueueActive || dev->RxQueue == NULL) {
    dropped = frame;
    InterlockedIncrement64(&dev->RxDroppedDisconnected);
  } else {
    if (dev->RxQueued >= VNIC_MAX_RX_QUEUED && !IsListEmpty(&dev->RxList)) {
      PLIST_ENTRY oldEntry = RemoveHeadList(&dev->RxList);
      dropped = CONTAINING_RECORD(oldEntry, VNIC_FRAME, Link);
      dev->RxQueued--;
      InterlockedIncrement64(&dev->RxDroppedQueueFull);
    }
    InsertTailList(&dev->RxList, &frame->Link);
    dev->RxQueued++;
    if (dev->RxNotifyEnabled) {
      dev->RxNotifyEnabled = 0;
      NetRxQueueNotifyMoreReceivedPacketsAvailable(dev->RxQueue);
    }
  }
  KeReleaseSpinLock(&dev->RxLock, irql);

  if (dropped != NULL) {
    ExFreeToNPagedLookasideList(&dev->FrameLookaside, dropped);
  }

  WdfRequestCompleteWithInformation(Request, STATUS_SUCCESS, Length);
}

static VOID VnicCtrlIoDeviceControl(_In_ WDFQUEUE Queue,
                                    _In_ WDFREQUEST Request,
                                    _In_ size_t OutputBufferLength,
                                    _In_ size_t InputBufferLength,
                                    _In_ ULONG IoControlCode) {
  VNIC_DEVICE *dev = VnicGetCtrl(WdfIoQueueGetDevice(Queue))->Dev;
  NTSTATUS st = STATUS_INVALID_DEVICE_REQUEST;
  size_t info = 0;

  UNREFERENCED_PARAMETER(OutputBufferLength);
  UNREFERENCED_PARAMETER(InputBufferLength);

  switch (IoControlCode) {
    case IOCTL_NEKODROP_VNIC_GET_INFO: {
      NEKODROP_VNIC_INFO *out = NULL;
      st = WdfRequestRetrieveOutputBuffer(Request, sizeof(*out), (PVOID *)&out, NULL);
      if (NT_SUCCESS(st)) {
        RtlZeroMemory(out, sizeof(*out));
        out->abi_version = NEKODROP_VNIC_ABI_VERSION;
        out->driver_major = NEKODROP_VNIC_DRV_MAJOR;
        out->driver_minor = NEKODROP_VNIC_DRV_MINOR;
        out->driver_build = NEKODROP_VNIC_DRV_BUILD;
        out->driver_rev = NEKODROP_VNIC_DRV_REV;
        out->mtu = NEKODROP_VNIC_MTU;
        out->max_frame_size = NEKODROP_VNIC_MAX_FRAME_SIZE;
        out->media_connected = (unsigned int)(InterlockedCompareExchange(&dev->MediaConnected, 0, 0) != 0 ? 1 : 0);
        out->net_luid = dev->NetLuid.Value;
        RtlCopyMemory(out->current_mac, dev->CurrentMac, 6);
        RtlCopyMemory(out->permanent_mac, dev->PermanentMac, 6);
        info = sizeof(*out);
      }
      break;
    }

    case IOCTL_NEKODROP_VNIC_GET_MAC: {
      PUCHAR out = NULL;
      st = WdfRequestRetrieveOutputBuffer(Request, 6, (PVOID *)&out, NULL);
      if (NT_SUCCESS(st)) {
        RtlCopyMemory(out, dev->CurrentMac, 6);
        info = 6;
      }
      break;
    }

    case IOCTL_NEKODROP_VNIC_SET_MAC: {
      const UCHAR *in = NULL;
      st = WdfRequestRetrieveInputBuffer(Request, 6, (PVOID *)&in, NULL);
      if (NT_SUCCESS(st)) {
        if (!VnicIsValidUnicastMac(in)) {
          st = STATUS_INVALID_PARAMETER;
        } else {
          NET_ADAPTER_LINK_LAYER_ADDRESS llAddr;
          RtlCopyMemory(dev->CurrentMac, in, 6);
          NET_ADAPTER_LINK_LAYER_ADDRESS_INIT(&llAddr, 6, dev->CurrentMac);
          NetAdapterSetCurrentLinkLayerAddress(dev->Adapter, &llAddr);
          VNIC_LOG("MAC updated to %02X:%02X:%02X:%02X:%02X:%02X",
                   dev->CurrentMac[0], dev->CurrentMac[1], dev->CurrentMac[2],
                   dev->CurrentMac[3], dev->CurrentMac[4], dev->CurrentMac[5]);
          info = 0;
        }
      }
      break;
    }

    case IOCTL_NEKODROP_VNIC_SET_MEDIA_STATUS: {
      const ULONG *in = NULL;
      st = WdfRequestRetrieveInputBuffer(Request, sizeof(ULONG), (PVOID *)&in, NULL);
      if (NT_SUCCESS(st)) {
        BOOLEAN up = (*in != 0) ? TRUE : FALSE;
        VnicSetLinkState(dev, up);
        if (!up) {
          VnicDrainFrameList(&dev->TxLock, &dev->TxList, &dev->TxQueued, &dev->FrameLookaside);
          VnicDrainFrameList(&dev->RxLock, &dev->RxList, &dev->RxQueued, &dev->FrameLookaside);
        }
        if (OutputBufferLength >= sizeof(ULONG)) {
          PULONG out = NULL;
          if (NT_SUCCESS(WdfRequestRetrieveOutputBuffer(Request, sizeof(ULONG), (PVOID *)&out, NULL))) {
            *out = up ? 1u : 0u;
            info = sizeof(ULONG);
          }
        }
      }
      break;
    }

    case IOCTL_NEKODROP_VNIC_GET_STATS: {
      NEKODROP_VNIC_STATS *out = NULL;
      st = WdfRequestRetrieveOutputBuffer(Request, sizeof(*out), (PVOID *)&out, NULL);
      if (NT_SUCCESS(st)) {
        KIRQL irql;
        RtlZeroMemory(out, sizeof(*out));
        out->tx_frames = (unsigned long long)InterlockedCompareExchange64(&dev->TxFrames, 0, 0);
        out->tx_bytes = (unsigned long long)InterlockedCompareExchange64(&dev->TxBytes, 0, 0);
        out->tx_dropped_queue_full = (unsigned long long)InterlockedCompareExchange64(&dev->TxDroppedQueueFull, 0, 0);
        out->tx_dropped_disconnected = (unsigned long long)InterlockedCompareExchange64(&dev->TxDroppedDisconnected, 0, 0);
        out->tx_dropped_invalid = (unsigned long long)InterlockedCompareExchange64(&dev->TxDroppedInvalid, 0, 0);
        out->rx_frames = (unsigned long long)InterlockedCompareExchange64(&dev->RxFrames, 0, 0);
        out->rx_bytes = (unsigned long long)InterlockedCompareExchange64(&dev->RxBytes, 0, 0);
        out->rx_dropped_queue_full = (unsigned long long)InterlockedCompareExchange64(&dev->RxDroppedQueueFull, 0, 0);
        out->rx_dropped_disconnected = (unsigned long long)InterlockedCompareExchange64(&dev->RxDroppedDisconnected, 0, 0);
        out->rx_dropped_invalid = (unsigned long long)InterlockedCompareExchange64(&dev->RxDroppedInvalid, 0, 0);

        KeAcquireSpinLock(&dev->TxLock, &irql);
        out->pending_tx_frames = dev->TxQueued;
        KeReleaseSpinLock(&dev->TxLock, irql);

        KeAcquireSpinLock(&dev->RxLock, &irql);
        out->pending_rx_frames = dev->RxQueued;
        KeReleaseSpinLock(&dev->RxLock, irql);

        out->open_count = (unsigned int)InterlockedCompareExchange(&dev->OpenCount, 0, 0);
        out->link_changes = (unsigned int)InterlockedCompareExchange(&dev->LinkChanges, 0, 0);
        info = sizeof(*out);
      }
      break;
    }

    default:
      st = STATUS_INVALID_DEVICE_REQUEST;
      break;
  }

  WdfRequestCompleteWithInformation(Request, st, info);
}

static NTSTATUS VnicCreateControlDevice(_In_ VNIC_DEVICE *Dev, _In_ PCUNICODE_STRING Suffix) {
  PWDFDEVICE_INIT ctrlInit = NULL;
  WDF_FILEOBJECT_CONFIG fileCfg;
  WDF_OBJECT_ATTRIBUTES ctrlAttrs;
  WDF_IO_QUEUE_CONFIG qCfg;
  WDFDEVICE ctrlDev = NULL;
  UNICODE_STRING devName;
  UNICODE_STRING symLink;
  WCHAR devBuf[160];
  WCHAR symBuf[160];
  NTSTATUS st;

  st = RtlStringCchPrintfW(devBuf, RTL_NUMBER_OF(devBuf), L"%s%wZ",
                           NEKODROP_VNIC_DEVNAME_PREFIX_W, Suffix);
  if (!NT_SUCCESS(st)) return st;
  st = RtlStringCchPrintfW(symBuf, RTL_NUMBER_OF(symBuf), L"%s%wZ",
                           NEKODROP_VNIC_SYMLINK_PREFIX_W, Suffix);
  if (!NT_SUCCESS(st)) return st;

  RtlInitUnicodeString(&devName, devBuf);
  RtlInitUnicodeString(&symLink, symBuf);

  ctrlInit = WdfControlDeviceInitAllocate(WdfGetDriver(), &SDDL_DEVOBJ_SYS_ALL_ADM_ALL);
  if (ctrlInit == NULL) {
    return STATUS_INSUFFICIENT_RESOURCES;
  }

  WdfDeviceInitSetDeviceType(ctrlInit, FILE_DEVICE_NETWORK);
  WdfDeviceInitSetCharacteristics(ctrlInit, FILE_DEVICE_SECURE_OPEN, FALSE);
  WdfDeviceInitSetExclusive(ctrlInit, TRUE);
  WdfDeviceInitSetIoType(ctrlInit, WdfDeviceIoDirect);

  st = WdfDeviceInitAssignName(ctrlInit, &devName);
  if (!NT_SUCCESS(st)) {
    WdfDeviceInitFree(ctrlInit);
    return st;
  }

  WDF_FILEOBJECT_CONFIG_INIT(&fileCfg, VnicCtrlFileCreate, WDF_NO_EVENT_CALLBACK, VnicCtrlFileCleanup);
  WdfDeviceInitSetFileObjectConfig(ctrlInit, &fileCfg, WDF_NO_OBJECT_ATTRIBUTES);

  WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&ctrlAttrs, VNIC_CTRL_CTX);
  st = WdfDeviceCreate(&ctrlInit, &ctrlAttrs, &ctrlDev);
  if (!NT_SUCCESS(st)) {
    if (ctrlInit != NULL) WdfDeviceInitFree(ctrlInit);
    return st;
  }
  VnicGetCtrl(ctrlDev)->Dev = Dev;

  st = WdfDeviceCreateSymbolicLink(ctrlDev, &symLink);
  if (!NT_SUCCESS(st)) {
    WdfObjectDelete(ctrlDev);
    return st;
  }

  WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(&qCfg, WdfIoQueueDispatchParallel);
  qCfg.EvtIoRead = VnicCtrlIoRead;
  qCfg.EvtIoWrite = VnicCtrlIoWrite;
  qCfg.EvtIoDeviceControl = VnicCtrlIoDeviceControl;
  st = WdfIoQueueCreate(ctrlDev, &qCfg, WDF_NO_OBJECT_ATTRIBUTES, &Dev->ControlIoQueue);
  if (!NT_SUCCESS(st)) {
    WdfObjectDelete(ctrlDev);
    return st;
  }

  WDF_IO_QUEUE_CONFIG_INIT(&qCfg, WdfIoQueueDispatchManual);
  st = WdfIoQueueCreate(ctrlDev, &qCfg, WDF_NO_OBJECT_ATTRIBUTES, &Dev->PendingReadQueue);
  if (!NT_SUCCESS(st)) {
    Dev->ControlIoQueue = NULL;
    WdfObjectDelete(ctrlDev);
    return st;
  }

  Dev->ControlDevice = ctrlDev;
  WdfControlFinishInitializing(ctrlDev);
  VNIC_LOG("control device ready: %wZ", &symLink);
  return STATUS_SUCCESS;
}

static VOID VnicDestroyControlDevice(_In_ VNIC_DEVICE *Dev) {
  InterlockedExchange(&Dev->ClientOpen, 0);
  VnicCancelAllPendingReads(Dev);

  if (Dev->ControlDevice != NULL) {
    WDFDEVICE ctrl = Dev->ControlDevice;
    Dev->ControlDevice = NULL;
    Dev->ControlIoQueue = NULL;
    Dev->PendingReadQueue = NULL;
    WdfObjectDelete(ctrl);
  }
}

static VOID VnicEvtSetReceiveFilter(_In_ NETADAPTER Adapter, _In_ NETRECEIVEFILTER ReceiveFilter) {
  VNIC_DEVICE *dev = VnicGetAdapter(Adapter)->Dev;
  NET_PACKET_FILTER_FLAGS flags = NetReceiveFilterGetPacketFilter(ReceiveFilter);
  InterlockedExchange(&dev->PacketFilter, (LONG)flags);
}

/* ----------------------------------------------------- PnP & DriverEntry */

static NTSTATUS VnicEvtPrepareHardware(_In_ WDFDEVICE Device,
                                       _In_ WDFCMRESLIST ResourcesRaw,
                                       _In_ WDFCMRESLIST ResourcesTranslated) {
  VNIC_DEVICE *dev = VnicGetDevice(Device);
  NETCONFIGURATION cfg = NULL;
  WDFSTRING instanceWdfStr = NULL;
  WDFSTRING macWdfStr = NULL;
  UNICODE_STRING instanceStr = {0};
  WCHAR fallbackSuffix[32];
  BOOLEAN hasInstanceId = FALSE;
  NTSTATUS st;

  UNREFERENCED_PARAMETER(ResourcesRaw);
  UNREFERENCED_PARAMETER(ResourcesTranslated);

  dev->NetLuid = NetAdapterGetNetLuid(dev->Adapter);

  st = NetAdapterOpenConfiguration(dev->Adapter, WDF_NO_OBJECT_ATTRIBUTES, &cfg);
  if (NT_SUCCESS(st)) {
    DECLARE_CONST_UNICODE_STRING(instKey, L"NetCfgInstanceId");
    if (NT_SUCCESS(NetConfigurationQueryString(cfg, &instKey, WDF_NO_OBJECT_ATTRIBUTES, &instanceWdfStr))) {
      WdfStringGetUnicodeString(instanceWdfStr, &instanceStr);
      if (instanceStr.Length > 0) {
        hasInstanceId = TRUE;
      }
    }

    VnicGenerateDefaultMac(hasInstanceId ? &instanceStr : NULL, dev->NetLuid.Value, dev->PermanentMac);
    RtlCopyMemory(dev->CurrentMac, dev->PermanentMac, 6);

    /* Read NetworkAddress override directly (supports ANY valid unicast MAC,
     * including factory OUI MACs rejected by tap-windows6). */
    DECLARE_CONST_UNICODE_STRING(macKey, L"NetworkAddress");
    if (NT_SUCCESS(NetConfigurationQueryString(cfg, &macKey, WDF_NO_OBJECT_ATTRIBUTES, &macWdfStr))) {
      UNICODE_STRING macStr;
      UCHAR parsed[6];
      WdfStringGetUnicodeString(macWdfStr, &macStr);
      if (VnicParseMacString(&macStr, parsed)) {
        RtlCopyMemory(dev->CurrentMac, parsed, 6);
        VNIC_LOG("using configured NetworkAddress %02X:%02X:%02X:%02X:%02X:%02X",
                 parsed[0], parsed[1], parsed[2], parsed[3], parsed[4], parsed[5]);
      }
      WdfObjectDelete(macWdfStr);
      macWdfStr = NULL;
    }

    NetConfigurationClose(cfg);
    cfg = NULL;
  } else {
    VnicGenerateDefaultMac(NULL, dev->NetLuid.Value, dev->PermanentMac);
    RtlCopyMemory(dev->CurrentMac, dev->PermanentMac, 6);
  }

  NET_ADAPTER_LINK_LAYER_CAPABILITIES llCaps;
  NET_ADAPTER_LINK_LAYER_CAPABILITIES_INIT(&llCaps, VNIC_LINK_SPEED_BPS, VNIC_LINK_SPEED_BPS);
  NetAdapterSetLinkLayerCapabilities(dev->Adapter, &llCaps);
  NetAdapterSetLinkLayerMtuSize(dev->Adapter, NEKODROP_VNIC_MTU);

  NET_ADAPTER_LINK_LAYER_ADDRESS permAddr, currAddr;
  NET_ADAPTER_LINK_LAYER_ADDRESS_INIT(&permAddr, 6, dev->PermanentMac);
  NET_ADAPTER_LINK_LAYER_ADDRESS_INIT(&currAddr, 6, dev->CurrentMac);
  NetAdapterSetPermanentLinkLayerAddress(dev->Adapter, &permAddr);
  NetAdapterSetCurrentLinkLayerAddress(dev->Adapter, &currAddr);

  NET_ADAPTER_TX_CAPABILITIES txCaps;
  NET_ADAPTER_TX_CAPABILITIES_INIT(&txCaps, 1);
  txCaps.FragmentRingNumberOfElementsHint = VNIC_TX_RING_HINT;

  NET_ADAPTER_RX_CAPABILITIES rxCaps;
  NET_ADAPTER_RX_CAPABILITIES_INIT_SYSTEM_MANAGED(&rxCaps, NEKODROP_VNIC_MAX_FRAME_SIZE, 1);
  rxCaps.FragmentRingNumberOfElementsHint = VNIC_RX_RING_HINT;

  NetAdapterSetDataPathCapabilities(dev->Adapter, &txCaps, &rxCaps);

  NET_ADAPTER_RECEIVE_FILTER_CAPABILITIES filterCaps;
  NET_ADAPTER_RECEIVE_FILTER_CAPABILITIES_INIT(&filterCaps, VnicEvtSetReceiveFilter);
  filterCaps.SupportedPacketFilters =
      NetPacketFilterFlagDirected |
      NetPacketFilterFlagMulticast |
      NetPacketFilterFlagAllMulticast |
      NetPacketFilterFlagBroadcast |
      NetPacketFilterFlagPromiscuous;
  filterCaps.MaximumMulticastAddresses = 64;
  NetAdapterSetReceiveFilterCapabilities(dev->Adapter, &filterCaps);

  /* Start disconnected until the user-mode Wi-Fi station brings the link up. */
  VnicSetLinkState(dev, FALSE);

  st = NetAdapterStart(dev->Adapter);
  if (!NT_SUCCESS(st)) {
    VNIC_LOG("NetAdapterStart failed: 0x%08x", st);
    if (instanceWdfStr != NULL) WdfObjectDelete(instanceWdfStr);
    return st;
  }

  if (!hasInstanceId) {
    RtlStringCchPrintfW(fallbackSuffix, RTL_NUMBER_OF(fallbackSuffix), L"%016llX", dev->NetLuid.Value);
    RtlInitUnicodeString(&instanceStr, fallbackSuffix);
  }

  st = VnicCreateControlDevice(dev, &instanceStr);
  if (instanceWdfStr != NULL) {
    WdfObjectDelete(instanceWdfStr);
  }
  if (!NT_SUCCESS(st)) {
    VNIC_LOG("VnicCreateControlDevice failed: 0x%08x", st);
    NetAdapterStop(dev->Adapter);
    return st;
  }

  VNIC_LOG("adapter started (LUID=0x%016llx, MAC=%02X:%02X:%02X:%02X:%02X:%02X)",
           dev->NetLuid.Value,
           dev->CurrentMac[0], dev->CurrentMac[1], dev->CurrentMac[2],
           dev->CurrentMac[3], dev->CurrentMac[4], dev->CurrentMac[5]);
  return STATUS_SUCCESS;
}

static NTSTATUS VnicEvtReleaseHardware(_In_ WDFDEVICE Device,
                                       _In_ WDFCMRESLIST ResourcesTranslated) {
  VNIC_DEVICE *dev = VnicGetDevice(Device);
  UNREFERENCED_PARAMETER(ResourcesTranslated);

  VnicDestroyControlDevice(dev);
  VnicSetLinkState(dev, FALSE);
  VnicDrainFrameList(&dev->TxLock, &dev->TxList, &dev->TxQueued, &dev->FrameLookaside);
  VnicDrainFrameList(&dev->RxLock, &dev->RxList, &dev->RxQueued, &dev->FrameLookaside);
  VNIC_LOG("hardware released");
  return STATUS_SUCCESS;
}

static VOID VnicEvtDeviceCleanup(_In_ WDFOBJECT DeviceObject) {
  VNIC_DEVICE *dev = VnicGetDevice((WDFDEVICE)DeviceObject);

  VnicDestroyControlDevice(dev);
  if (dev->LookasideInit) {
    VnicDrainFrameList(&dev->TxLock, &dev->TxList, &dev->TxQueued, &dev->FrameLookaside);
    VnicDrainFrameList(&dev->RxLock, &dev->RxList, &dev->RxQueued, &dev->FrameLookaside);
    ExDeleteNPagedLookasideList(&dev->FrameLookaside);
    dev->LookasideInit = FALSE;
  }
}

static NTSTATUS VnicEvtDeviceAdd(_In_ WDFDRIVER Driver, _Inout_ PWDFDEVICE_INIT DeviceInit) {
  WDF_PNPPOWER_EVENT_CALLBACKS pnp;
  WDF_OBJECT_ATTRIBUTES devAttrs;
  WDF_OBJECT_ATTRIBUTES adapterAttrs;
  WDFDEVICE device = NULL;
  NETADAPTER_INIT *adapterInit = NULL;
  NET_ADAPTER_DATAPATH_CALLBACKS datapath;
  NETADAPTER adapter = NULL;
  NTSTATUS st;

  UNREFERENCED_PARAMETER(Driver);

  st = NetDeviceInitConfig(DeviceInit);
  if (!NT_SUCCESS(st)) {
    return st;
  }

  WDF_PNPPOWER_EVENT_CALLBACKS_INIT(&pnp);
  pnp.EvtDevicePrepareHardware = VnicEvtPrepareHardware;
  pnp.EvtDeviceReleaseHardware = VnicEvtReleaseHardware;
  WdfDeviceInitSetPnpPowerEventCallbacks(DeviceInit, &pnp);

  WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&devAttrs, VNIC_DEVICE);
  devAttrs.EvtCleanupCallback = VnicEvtDeviceCleanup;
  st = WdfDeviceCreate(&DeviceInit, &devAttrs, &device);
  if (!NT_SUCCESS(st)) {
    return st;
  }

  VNIC_DEVICE *dev = VnicGetDevice(device);
  RtlZeroMemory(dev, sizeof(*dev));
  dev->Device = device;
  KeInitializeSpinLock(&dev->TxLock);
  KeInitializeSpinLock(&dev->RxLock);
  InitializeListHead(&dev->TxList);
  InitializeListHead(&dev->RxList);
  ExInitializeNPagedLookasideList(&dev->FrameLookaside,
                                  NULL,
                                  NULL,
                                  POOL_NX_ALLOCATION,
                                  sizeof(VNIC_FRAME),
                                  VNIC_POOL_TAG,
                                  0);
  dev->LookasideInit = TRUE;

  adapterInit = NetAdapterInitAllocate(device);
  if (adapterInit == NULL) {
    return STATUS_INSUFFICIENT_RESOURCES;
  }

  NET_ADAPTER_DATAPATH_CALLBACKS_INIT(&datapath, VnicEvtCreateTxQueue, VnicEvtCreateRxQueue);
  NetAdapterInitSetDatapathCallbacks(adapterInit, &datapath);

  WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(&adapterAttrs, VNIC_ADAPTER_CTX);
  st = NetAdapterCreate(adapterInit, &adapterAttrs, &adapter);
  NetAdapterInitFree(adapterInit);
  if (!NT_SUCCESS(st)) {
    return st;
  }

  VnicGetAdapter(adapter)->Dev = dev;
  dev->Adapter = adapter;
  return STATUS_SUCCESS;
}

NTSTATUS DriverEntry(_In_ PDRIVER_OBJECT DriverObject, _In_ PUNICODE_STRING RegistryPath) {
  WDF_DRIVER_CONFIG config;
  NTSTATUS st;

  ExInitializeDriverRuntime(DrvRtPoolNxOptIn);

  WDF_DRIVER_CONFIG_INIT(&config, VnicEvtDeviceAdd);
  config.DriverPoolTag = VNIC_POOL_TAG;

  st = WdfDriverCreate(DriverObject, RegistryPath, WDF_NO_OBJECT_ATTRIBUTES, &config, WDF_NO_HANDLE);
  VNIC_LOG("DriverEntry status=0x%08x", st);
  return st;
}
