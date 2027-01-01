import { hashSelection, type HashMessage, type Selection } from './fileHash';

const report = (message: HashMessage) => self.postMessage(message);
self.onmessage = (event: MessageEvent<Selection>) => {
  void hashSelection(event.data, bytes => report({ bytes })).then(report, () => report({ failed: true }));
};
