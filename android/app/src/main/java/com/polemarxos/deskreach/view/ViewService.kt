package com.polemarxos.deskreach.view

import android.app.Service
import android.content.Intent
import android.os.IBinder

/** Only there to notice that the user swiped DeskReach away while connected: the other side must hear about it at once. */
class ViewService : Service() {
    override fun onBind(i: Intent?): IBinder? = null
    override fun onStartCommand(i: Intent?, flags: Int, id: Int) = START_NOT_STICKY
    override fun onTaskRemoved(i: Intent?) {
        Viewing.close()
        Thread.sleep(700)          // Android ends the process right after this
        stopSelf()
    }
}
