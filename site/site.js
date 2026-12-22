// The demo on the project page. It works like samples/Semdis.Quickstart: words with the same meaning share a dimension, and a stored
// question is a hit when the cosine similarity reaches the threshold. Nothing you type leaves the page.
'use strict';

const THRESHOLD = 0.9;
const MEANINGS = [
  ['reset', 'change', 'forgot', 'forgotten', 'recover', 'update'],
  ['password', 'passcode', 'login', 'pin'],
  ['refund', 'money', 'refunded', 'reimbursed'],
  ['order', 'parcel', 'package', 'delivery', 'shipment'],
  ['where', 'track', 'find', 'locate'],
  ['when', 'long', 'soon', 'time'],
  ['cancel', 'stop', 'end'],
  ['subscription', 'plan', 'membership'],
];
const DIMENSION = new Map(MEANINGS.flatMap((words, index) => words.map((word) => [word, index])));

// One list per company: a question is only ever compared with the questions of the same scope.
const caches = {
  Contoso: [
    ['How do I reset my password?', 'Use the Forgot password link on the sign-in page.'],
    ['When do I get my refund?', 'Refunds arrive within five working days.'],
    ['Where is my order?', 'Open Orders and choose Track.'],
  ],
  Fabrikam: [['How do I cancel my subscription?', 'Go to Billing and choose Cancel plan.']],
};

const $ = (id) => document.getElementById(id);
const canonical = (text) => text.trim().replace(/\s+/g, ' ').normalize('NFC'); // like the default exact match: letter case counts

function embed(text) {
  const vector = new Array(MEANINGS.length + 1).fill(0);
  for (const word of text.toLowerCase().split(/[^\p{L}\p{N}]+/u)) {
    if (DIMENSION.has(word)) vector[DIMENSION.get(word)]++;
  }
  return vector;
}

function cosine(a, b) {
  const dot = (x, y) => x.reduce((sum, value, i) => sum + value * y[i], 0);
  const length = Math.sqrt(dot(a, a) * dot(b, b));
  return length === 0 ? 0 : dot(a, b) / length;
}

function element(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text !== undefined) node.textContent = text;
  return node;
}

function show(verdict, detail, answer) {
  const line = element('p', 'verdict');
  line.append(element('strong', '', verdict), ` ${detail}`);
  $('outcome').replaceChildren(line, element('p', 'answer', answer));
}

function ask() {
  const question = canonical($('question').value);
  const company = $('tenant').value;
  if (!question) {
    show('Nothing to look up.', '', 'Type a question first.');
    return;
  }

  const stored = caches[company];
  const vector = embed(question);
  const exact = stored.findIndex(([text]) => text === question);
  const scores = stored.map(([text], index) => (index === exact ? 1 : cosine(vector, embed(text))));
  const best = exact >= 0 ? exact : scores.indexOf(Math.max(...scores));
  const hit = exact >= 0 || scores[best] >= THRESHOLD;

  $('caption').textContent = `What ${company} has in its cache, and how close each question is. A hit needs ${THRESHOLD.toFixed(2)}.`;
  $('rows').replaceChildren(...stored.map(([text], index) => {
    const row = element('tr', hit && index === best ? 'hit' : '');
    const cell = element('td');
    const bar = element('span', 'bar');
    bar.style.setProperty('--s', scores[index]);
    cell.append(bar, element('span', 'num', scores[index].toFixed(2)));
    row.append(element('td', '', text), cell);
    return row;
  }));

  if (exact >= 0) show('Exact hit.', 'The same words, so not even the embedding model was called.', stored[exact][1]);
  else if (hit) show('Semantic hit.', 'The model was not called.', stored[best][1]);
  else {
    show('Miss.', `Nothing in ${company}'s cache is close enough.`, 'Your model answers this one. Ask it again to get the stored answer.');
    if (stored.length < 8) stored.push([question, 'The answer your model gave last time.']);
  }
}

$('ask').addEventListener('submit', (event) => { event.preventDefault(); ask(); });
$('tries').addEventListener('click', ({ target }) => {
  if (!target.dataset.q) return;
  $('question').value = target.dataset.q;
  $('tenant').value = target.dataset.tenant ?? 'Contoso';
  ask();
});
$('tries').hidden = false;
