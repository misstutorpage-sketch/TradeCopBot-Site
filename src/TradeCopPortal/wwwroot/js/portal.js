const $ = id => document.getElementById(id);
const params = new URLSearchParams(window.location.search);
const urlUserId = params.get('user');
const urlReference = params.get('reference');

function showPackage(userId, paid) {
  $('result-note').textContent = paid
    ? 'Payment confirmed. User ID ' + userId + '. Download includes your activated signed policy.'
    : 'User ID ' + userId + '. Demo package includes a signed license, signed policy and private setup link.';
  $('download').href = '/api/users/' + encodeURIComponent(userId) + '/package';
  $('download').textContent = paid
    ? 'Download activated package + signed files'
    : 'Download installer + signed files';
  $('result').classList.remove('hidden');
}

async function loadStatus(userId, reference) {
  try {
    const status = await fetch('/api/users/' + encodeURIComponent(userId) + '/status').then(r => r.json());
    if (status.paid) {
      showPackage(userId, true);
      $('pay-note').textContent = 'Payment confirmed. You can download your activated package.';
      return;
    }

    if (reference) {
      const verify = await fetch('/api/payment/verify?userId=' + encodeURIComponent(userId)
        + '&reference=' + encodeURIComponent(reference));
      if (verify.ok) {
        showPackage(userId, true);
        $('pay-note').textContent = 'Payment confirmed. You can download your activated package.';
        return;
      }
    }

    showPackage(userId, false);
    if (params.get('cancel') === '1') $('pay-note').textContent = 'Payment was cancelled. No activation was issued.';
  } catch (err) {
    $('pay-note').textContent = 'Could not load payment status: ' + err.message;
  }
}

(async function loadBrokers() {
  try {
    const brokers = await fetch('/api/brokers').then(r => r.json());
    const select = $('broker');
    for (const b of brokers) {
      const opt = document.createElement('option');
      opt.value = b.key;
      opt.textContent = b.label + ' — ' + b.note;
      select.appendChild(opt);
    }
  } catch (e) {
    $('pay-note').textContent = 'Could not load broker list: ' + e.message;
  }
})();

$('signup').addEventListener('submit', async e => {
  e.preventDefault();
  const payload = {
    name: $('name').value.trim(),
    email: $('email').value.trim(),
    brokerKey: $('broker').value,
    fingerprint: $('fingerprint').value.trim(),
    plan: $('plan').value
  };
  try {
    const res = await fetch('/api/users', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    });
    if (!res.ok) throw new Error((await res.text()) || res.statusText);
    const user = await res.json();
    window.currentUserId = user.id;
    showPackage(user.id, false);
  } catch (err) {
    alert('Could not create package: ' + err.message);
  }
});

document.querySelectorAll('.pay-btn').forEach(button => {
  button.addEventListener('click', async () => {
    const id = window.currentUserId;
    if (!id) {
      $('pay-note').textContent = 'Create your package first.';
      return;
    }
    try {
      const method = button.dataset.method || 'both';
      $('pay-note').textContent = method === 'mpesa'
        ? 'Starting M-PESA STK push...'
        : 'Opening secure Paystack checkout...';
      const res = await fetch('/api/payment/checkout', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ userId: id, method })
      });
      if (!res.ok) throw new Error((await res.text()) || res.statusText);
      const result = await res.json();
      if (!result.url) throw new Error('No checkout URL returned.');
      window.location.href = result.url;
    } catch (err) {
      $('pay-note').textContent = 'Payment could not start: ' + err.message;
    }
  });
});

if (urlUserId) {
  window.currentUserId = urlUserId;
  loadStatus(urlUserId, urlReference);
}
