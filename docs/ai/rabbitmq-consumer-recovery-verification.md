# RabbitMQ consumer recovery — live broker verification

Record of the runs behind the claims about consumer channel recovery in `docs/ai/CONTEXT.md` ("Consumer channel recovery — channel closed or consumer cancelled by the broker") and the user documentation of the consumer acknowledgement timeout. Each section states the question, the setup and what was observed. Mechanisms are stated only where they were observed; nothing here generalises beyond the versions and queue types named.

## Setup

- Brokers: RabbitMQ 3.13.7 and RabbitMQ 4.4.1 (official `-management` images, single node, default configuration), RabbitMQ.Client 7.2.2.
- A throwaway console harness called the real `RabbitMqConnectionPool`, `RabbitMqMessageBusClient.CreateProcessor` and `RabbitMqMessageBusProcessor` (so `RabbitMqConsumerChannelRecovery` with its default 5 second retry), and, where noted, the plain RabbitMQ client without Flowly.
- Classic queues on 3.13.7 got the queue argument `x-consumer-timeout` of 5000 ms. Quorum queues on 4.4.1 got a `consumer-timeout` policy of 10000 ms (30000 ms for the prefetch test).
- Consumers, ready and unacknowledged counts were read with `rabbitmqctl list_consumers`, `list_queues` and `list_channels` every 0.5 to 1.5 seconds; the consumer connection was dropped with the management API (`CONNECTION_FORCED`) or, for the connection-down test, cut by a TCP proxy between the client and the broker. Times are seconds after the first delivery.
- Handlers either ignored their cancellation token for a fixed time or honoured it; a redelivered message was acknowledged at once.

## Several concurrent handlers after a channel close (3.13.7, classic queue)

Question: with `MaxConcurrentCalls` 4, does releasing the closed channel wait for every running handler or only for one?

Four messages delivered at once. Handler A ignored its token for 90 s, B for 150 s, C and D honoured it.

- The broker closed the channel with `406 PRECONDITION_FAILED - delivery acknowledgement on channel 1 timed out` 60 s after delivery (with a 5 s timeout; the same 60 s in a second run). All four tokens were cancelled at that moment; C and D returned at once, their acknowledgements failed with `AlreadyClosedException`.
- A returned at 90 s, B at 150 s. Consuming resumed on a new channel at 150 s, when B returned: releasing the closed channel waited for every handler still running on it, not only for one. The queue had no consumer from 60 s to 150 s (four messages ready).
- All four messages were redelivered (`redelivered = true`) to the replacement consumer at 150 s. One consumer afterwards.

## Late acknowledgement after a quorum queue cancel (4.4.1)

Question: does the broker answer an acknowledgement of a delivery it already returned with a channel error (406), or ignore it? Is the message redelivered?

Through Flowly, `MaxConcurrentCalls` 1, handler ignoring its token for 60 s:

- The broker cancelled the consumer between 10 and 20 s (queue consumer count zero, message ready). The client passed the cancellation to Flowly only at 60 s, when the running handler returned: the client dispatches the cancel behind the running delivery. The queue had no consumer for about 40 s, with the message ready.
- The handler's acknowledgement at 60 s went out on the old channel, which was still open; no channel error followed. Flowly then closed the old channel (reply code 200) and resumed on a new one at 60 s; the message was redelivered (`redelivered = true`) and acknowledged there. The late acknowledgement did not settle the message.

With the plain client (prefetch 1, no Flowly), acknowledging the returned delivery on the still-open channel some time after the cancel:

- 25 s and 50 s after the cancel: no error, the channel stayed open, the message stayed ready (passive declare count 1 before and after) and was then fetched with `redelivered = true`.
- 5 s after the cancel (twice) and 9 s after it: no error, the channel stayed open, but the queue reported 0 ready messages after the acknowledgement while the channel stayed open; once the channel was closed the message was ready again with `redelivered = true` and `x-acquired-count` 2. It was not settled. The cancelled consumer was still listed by `list_consumers` for 5 to 10 s after the cancel. Why the message left the ready state in that window was not determined.

In no run did a late acknowledgement close the channel or settle the returned message.

## Prefetch above one on a quorum queue cancel (4.4.1)

Question: which other unacknowledged deliveries does the cancel return, and are their acknowledgements valid on the same channel?

Timeout 30 s, prefetch 3. A delivered at 0 s, B and C at 25 s.

- Plain client: the broker cancelled the consumer at 30 s and returned only A (the one past the timeout): 1 message ready, 2 still unacknowledged on the channel. Acknowledging B and C on the same channel 3 s and 6 s after the cancel raised no error and settled them (they were never redelivered); A, acknowledged 9 s after the cancel, behaved as in the 5 s case above and was ready again after the channel closed.
- Through Flowly (`MaxConcurrentCalls` 3, all three handlers ignoring their tokens until 75, 85 and 95 s): the cancel at about 30 s returned A; B and C stayed on the channel. At 55 s, 30 s after B and C were delivered, the broker closed the channel with `406 PRECONDITION_FAILED - delivery acknowledgement on channel 1 timed out`, and all three tokens were cancelled. Flowly's recovery started from that close. The cancel notification reached Flowly only at 75 s, when the first handler returned (all three dispatch slots had been busy). Consuming resumed at 95 s, when the last handler returned, and all three messages were redelivered to the replacement.

So on a quorum queue the cancel leaves the channel open only while no delivery that the cancel did not return exceeds the timeout in turn; then the broker closes the channel as on 3.13.7.

## Connection drop after a cancel (4.4.1, quorum queue)

Expected by the design: exactly one consumer afterwards, on the replacement channel.

- Drop after the recovery had resumed (cancel at about 15 s, resume at 40 s, drop at 50 s): the client restored only the replacement's consumer (same tag) 5 s later. One consumer.
- Drop at 25 s, after the broker cancel but while the handler still ran (so before the cancel had reached Flowly): the client reported the connection loss at once and restored the cancelled consumer under its original tag at 30 s; the broker accepted it (one consumer) and redelivered the message, which the restored consumer handled at once although the first handler, with `MaxConcurrentCalls` 1, was still running (until 40 s). When that handler returned, the cancel the client had queued before the drop reached Flowly, which replaced the channel: at 41.7 s one consumer, with a new tag, on the replacement channel.

## Cancel while the connection is down (4.4.1, quorum queue)

Question: is a cancel that arrives while the connection is down kept and acted on once the connection is back?

A TCP proxy stopped forwarding 1.5 s after delivery. The broker cancelled the consumer while frames were held in the proxy (consumer count zero at 21 s); at 24 s the proxy connections were cut, dropping the held frames, and new connections were let through.

- The client never received the cancel and did not act on it; Flowly's recovery did not run (no error logged, only the warning for a channel closed with its connection).
- The client's connection recovery restored the consumer at 29 s under its original tag, the broker accepted it (one consumer) and redelivered the message, which was handled at once while the first handler (`MaxConcurrentCalls` 1) still ran until 90 s. Its late acknowledgement was sent without effect on the channel. One consumer until the end.

## Connection drop after a channel close (3.13.7, classic queue)

Question: during a connection drop after a broker channel close, does the client restore the broker-closed channel's consumer before the processor releases the channel?

`MaxConcurrentCalls` 1, handler ignoring its token for 90 s. Consumers on the queue at each step:

| Time | Event | Consumers |
|---|---|---|
| 0 s | delivered | 1 |
| 60 s | broker closed the channel (406), token cancelled | 0 |
| 70 s | consumer connection dropped by the broker | 0 |
| 90 s | handler returned; the client reported the connection shutdown only now; Flowly found the connection closed and retried | 0 |
| 95 s | client connection recovery succeeded, restoring no consumer | 0 |
| 100 s | Flowly resumed on a new channel, message redelivered | 1 |

The client reported the connection shutdown only when the running handler returned, 20 s after the drop, and restored no consumer of the closed channel. Exactly one consumer afterwards.

## Batch receiver after a channel close (3.13.7, classic queue)

Question: does the batch receiver (`CreateReceiver`, `RabbitMqMessageBusReceiver`) resume after the broker closes its channel, and what happens to the deliveries it had received on that channel?

A harness called the real `RabbitMqConnectionPool`, `RabbitMqMessageBusClient.CreateReceiver`, `ReceiveMessages` and `CompleteMessages`, with batch size 3 (prefetch 3) on a classic queue with `x-consumer-timeout` 5000 ms.

- Batch held unacknowledged: three messages were received as one batch and held for 75 s. The broker closed the channel with `406 PRECONDITION_FAILED - delivery acknowledgement on channel 2 timed out` at 60 s, and consuming resumed on a new channel at once (the receiver's consumer callback only buffers, so nothing held up the release of the closed channel). `CompleteMessages` at 75 s skipped the three acknowledgements and logged the warning. The next `ReceiveMessages` returned the same three messages, which were acknowledged on the new channel.
- Deliveries buffered during a long handler: six messages were published, and the first batch was acknowledged before its 75 s handler started (as in at-most-once mode), so the next three were delivered into the buffer. The broker closed the channel for them at 60 s, and consuming resumed at once. The next `ReceiveMessages` at 75 s dropped the three buffered deliveries with the warning and returned the same three messages redelivered on the new channel.
- In both runs the queue had one consumer and no ready messages afterwards.
- Same setup as the second run, but with the connection closed at 20 s (`rabbitmqctl close_all_connections`) instead of a channel close: the close was logged as a connection loss and the client's recovery restored the consumer. The three buffered deliveries were handed out as a batch, and the broker delivered the same three again in the following batch, so they were handled twice. Re-run with the receiver dropping buffered deliveries whose delivery cancellation token is cancelled (the client cancels it on any shutdown of the channel incarnation, including a connection loss), six messages published, batch 1 acknowledged before a 40 s wait, connection closed at 20 s: batch 2 was m4,m5,m6 (the redelivered copies) and the following batches were empty, so each message was handled once; the queue had no ready or unacknowledged messages afterwards. The run without the change in the same harness reproduced the duplicate batch.
