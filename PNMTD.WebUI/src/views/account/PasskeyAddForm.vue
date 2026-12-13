<script setup lang="ts">
import Button from 'primevue/button'
import InputOtp from 'primevue/inputotp'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Password from 'primevue/password'
import { ref, useId } from 'vue'
import { authApi, type PasskeyItem } from '@/api/auth'
import { ApiError } from '@/api/client'
import { createPasskey, passkeyMessage } from '@/api/webauthn'

/**
 * Adding a passkey or security key (docs/more-features-2-plan.md §3.4): a name, the password (or the code) when the sign-in is more than
 * 10 minutes old, then the browser's own dialog. Used on Account → Security and on the required setup.
 */
const props = defineProps<{ needsStepUp: boolean; stepUpWith: string }>()
const emit = defineEmits<{ added: [item: PasskeyItem] }>()
const uid = useId()

const name = ref('')
const password = ref('')
const code = ref('')
const busy = ref(false)
const error = ref<string | null>(null)
const errors = ref<{ name?: string; password?: string; code?: string }>({})

async function add() {
  busy.value = true
  error.value = null
  errors.value = {}
  try {
    const options = await authApi.passkeyOptions(
      props.needsStepUp ? { password: password.value, code: code.value } : {},
    )
    const credential = await createPasskey(options)
    const item = await authApi.addPasskey(name.value.trim(), credential)
    name.value = password.value = code.value = ''
    emit('added', item)
  } catch (e) {
    if (e instanceof ApiError && Object.keys(e.errors).length) {
      errors.value = { name: e.field('name'), password: e.field('password'), code: e.field('code') }
      if (!errors.value.name && !errors.value.password && !errors.value.code) error.value = e.message
    } else if (e instanceof ApiError) {
      error.value = e.message
    } else {
      error.value = passkeyMessage(e) ?? (e instanceof DOMException ? null : 'The passkey could not be added.')
    }
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <form class="form" novalidate @submit.prevent="add">
    <Message v-if="error" severity="error" :closable="false" role="alert">{{ error }}</Message>
    <div class="field">
      <label :for="`${uid}-name`">Name <span class="muted">(optional)</span></label>
      <InputText
        :id="`${uid}-name`"
        v-model="name"
        maxlength="100"
        placeholder="e.g. YubiKey 5C, iPhone, this laptop"
        :invalid="!!errors.name"
      />
      <small v-if="errors.name" class="field-error">{{ errors.name }}</small>
    </div>
    <template v-if="needsStepUp">
      <div v-if="stepUpWith === 'code'" class="field">
        <label :id="`${uid}-code-label`">Code from your authenticator app</label>
        <InputOtp
          v-model="code"
          :length="6"
          integer-only
          :aria-labelledby="`${uid}-code-label`"
          :invalid="!!errors.code"
        />
        <small v-if="errors.code" class="field-error">{{ errors.code }}</small>
      </div>
      <div v-else class="field">
        <label :for="`${uid}-password`">Your password</label>
        <input type="text" name="username" autocomplete="username" hidden />
        <Password
          v-model="password"
          :input-id="`${uid}-password`"
          :feedback="false"
          toggle-mask
          fluid
          :invalid="!!errors.password"
          :input-props="{ autocomplete: 'current-password' }"
        />
        <small v-if="errors.password" class="field-error">{{ errors.password }}</small>
      </div>
    </template>
    <div class="form-actions">
      <Button type="submit" label="Add passkey or security key" icon="pi pi-key" :loading="busy" />
      <slot name="actions" />
    </div>
  </form>
</template>
